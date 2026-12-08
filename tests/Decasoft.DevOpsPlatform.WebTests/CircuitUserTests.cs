using System.Globalization;
using System.Net;
using System.Security.Claims;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// The real sign-in callback, Program.cs registrations and runners; the user store is in memory (the SQL-backed
// versions are in IntegrationTests.UserSignInTests).
[TestClass]
public sealed class CircuitUserTests
{
    private const string UserIdClaim = "platform_user_id";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ACircuitOperationSeesTheSignedInUsersPlatformIdObjectIdAndRoles()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        var sessionUser = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, sessionUser, TestContext.CancellationToken);

        var seen = await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken);

        Assert.AreEqual(int.Parse(sessionUser.FindFirst(UserIdClaim)!.Value, CultureInfo.InvariantCulture), seen.UserId);
        Assert.IsGreaterThan(0, seen.UserId);
        Assert.AreEqual(Guid.Parse(LocalEntra.DefaultObjectId), seen.ObjectId);
        Assert.AreEqual("Viewer", Assert.ContainsSingle(seen.Roles));
    }

    [TestMethod]
    public async Task ATokenWithoutAnObjectIdSignsNobodyIn()
    {
        using var entra = new LocalEntra { Roles = ["Requester"], ObjectId = null };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();

        using var callback = await EntraSignIn.PostCallbackAsync(client, TestContext.CancellationToken);
        using var session = await client.GetAsync(new Uri(ClaimsEchoStartupFilter.Path, UriKind.Relative), TestContext.CancellationToken);

        Assert.AreNotEqual("/inventory", callback.Headers.Location?.OriginalString);
        Assert.AreEqual(HttpStatusCode.Unauthorized, session.StatusCode, "No session cookie was issued.");
    }

    [TestMethod]
    public async Task ACircuitWithoutAPlatformSessionRunsNothing()
    {
        await using var factory = new WebHostFactory();
        // What a cookie from before platform users existed carries: Entra's claims only.
        var entraOnly = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("name", "Old Cookie"), new Claim("oid", LocalEntra.DefaultObjectId), new Claim("roles", "Admin")],
            "Cookies", "name", "roles"));
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, entraOnly, TestContext.CancellationToken);
        var ran = false;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => circuit.Runner.RunAsync<ICurrentUser, int>(
            (_, _) =>
            {
                ran = true;
                return Task.FromResult(0);
            },
            TestContext.CancellationToken));

        Assert.AreEqual("auth.session_ended", error.Code);
        Assert.AreEqual(DomainErrorKind.Forbidden, error.Kind);
        Assert.IsFalse(ran);
    }

    [TestMethod]
    public async Task AfterTheRevalidationIntervalACircuitWhoseSessionEndedLosesAccess()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = new WebHostFactory(
            localEntra: entra,
            timeProvider: time,
            settings: new Dictionary<string, string>
            {
                ["Session:Lifetime"] = "01:00:00",
                ["Session:RevalidationInterval"] = "00:00:00.200",
            });
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken), TestContext.CancellationToken);
        var signedOut = new TaskCompletionSource<AuthenticationState>(TaskCreationOptions.RunContinuationsAsynchronously);
        circuit.Authentication.AuthenticationStateChanged += state => _ = state.ContinueWith(t => signedOut.TrySetResult(t.Result), TaskScheduler.Default);

        await Task.Delay(TimeSpan.FromMilliseconds(700), TestContext.CancellationToken);
        Assert.IsFalse(signedOut.Task.IsCompleted, "Revalidation must keep a session that is still open.");
        await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken);

        time.Advance(TimeSpan.FromHours(1));
        var state = await signedOut.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);

        Assert.IsFalse(state.User.Identity?.IsAuthenticated ?? false);
        Assert.IsFalse((await circuit.Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false);
        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken));
        Assert.AreEqual("auth.session_ended", error.Code);
    }

    // A revocation no push reached (another process, or a save that committed and then threw): only the runner's read sees it.
    [TestMethod]
    public async Task ASessionEndedWithoutAPushRefusesTheCircuitsNextOperation()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: new Dictionary<string, string> { ["Session:RevalidationInterval"] = "01:00:00" });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var userId = (await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken)).UserId;

        await TestCircuit.RevokeWithoutPushAsync(factory.Services, userId, TestContext.CancellationToken);

        Assert.IsTrue((await circuit.Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false, "Arranged: nothing told the circuit.");
        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken));
        Assert.AreEqual("auth.session_ended", error.Code);
    }

    [TestMethod]
    public async Task AnOperationRefusedForAnEndedSessionSignsTheCircuitOut()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: new Dictionary<string, string> { ["Session:RevalidationInterval"] = "01:00:00" });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var userId = (await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken)).UserId;
        await TestCircuit.RevokeWithoutPushAsync(factory.Services, userId, TestContext.CancellationToken);

        await Assert.ThrowsExactlyAsync<DomainException>(() => circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken));

        Assert.IsFalse((await circuit.Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false);
    }

    [TestMethod]
    public async Task AnIdleCircuitRevalidatesWithoutReadingItsUser()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: new Dictionary<string, string> { ["Session:RevalidationInterval"] = "00:00:00.100" });
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken), TestContext.CancellationToken);
        var users = (InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>();
        var before = users.ReadsById;

        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.CancellationToken);

        Assert.AreEqual(0, users.ReadsById - before, "Revalidation reads nothing from the database.");
        Assert.IsTrue((await circuit.Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false);
    }

    [TestMethod]
    public async Task TheSessionCookieEndsAtTheSessionLifetimeAndDoesNotSlide()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = new WebHostFactory(
            localEntra: entra,
            timeProvider: time,
            settings: new Dictionary<string, string> { ["Session:Lifetime"] = "01:00:00" });
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);

        time.Advance(TimeSpan.FromMinutes(45));
        using var beforeTheEnd = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        time.Advance(TimeSpan.FromMinutes(16));
        using var afterTheEnd = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, beforeTheEnd.StatusCode);
        Assert.AreEqual(HttpStatusCode.Redirect, afterTheEnd.StatusCode, "A request at 45 minutes did not extend the session.");
        Assert.StartsWith(
            WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/authorize?",
            afterTheEnd.Headers.Location!.AbsoluteUri);
    }

    [TestMethod]
    public async Task ABackgroundJobStepCannotReadTheCurrentUser()
    {
        await using var factory = new WebHostFactory();
        var runner = factory.Services.GetRequiredService<IBackgroundOperationRunner>();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            runner.RunAsync<ICurrentUser, int>((user, _) => Task.FromResult(user.UserId), TestContext.CancellationToken));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            runner.RunAsync<ICurrentUser, Guid>((user, _) => Task.FromResult(user.ObjectId), TestContext.CancellationToken));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            runner.RunAsync<ICurrentUser, int>((user, _) => Task.FromResult(user.Roles.Count), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task TheCircuitRunnerCannotBeHeldBySingletons()
    {
        await using var factory = new WebHostFactory();

        Assert.ThrowsExactly<InvalidOperationException>(() => factory.Services.GetRequiredService<IOperationRunner>());
    }
}
