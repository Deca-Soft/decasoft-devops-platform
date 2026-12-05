using System.Net;
using System.Security.Claims;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.WebTests;

// Forged claims, old cookies, sign-out and roleless accounts, through the real callback, cookie and runner; the user
// store is in memory (the SQL-backed versions are in IntegrationTests.UserSignInTests).
[TestClass]
public sealed class SessionSecurityTests
{
    private static readonly Dictionary<string, string> FastRevalidation = new() { ["Session:RevalidationInterval"] = "00:00:00.200" };

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("platform_user_id")]
    [DataRow("platform_session_expires")]
    [DataRow("Platform_User_Id")]
    [DataRow("PLATFORM_SESSION_EXPIRES")]
    [DataRow("Platform_Session_Issued")]
    public async Task ATokenCarryingAPlatformClaimInAnyCasingSignsNobodyIn(string claimType)
    {
        using var entra = new LocalEntra { Roles = ["Admin"] };
        entra.ExtraClaims[claimType] = "999";
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();

        using var callback = await EntraSignIn.PostCallbackAsync(client, TestContext.CancellationToken);
        using var session = await client.GetAsync(new Uri(ClaimsEchoStartupFilter.Path, UriKind.Relative), TestContext.CancellationToken);

        Assert.AreNotEqual("/inventory", callback.Headers.Location?.OriginalString);
        Assert.AreEqual(HttpStatusCode.Unauthorized, session.StatusCode, "No session cookie was issued.");
    }

    [TestMethod]
    public async Task ACircuitWhoseUserHasTwoPlatformUserIdsRunsNothing()
    {
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        var sessionUser = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);
        ((ClaimsIdentity)sessionUser.Identity!).AddClaim(new Claim("platform_user_id", "999"));
        await using var circuit = TestCircuit.Open(factory.Services, sessionUser);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken));

        Assert.AreEqual("auth.session_ended", error.Code);
    }

    [TestMethod]
    public async Task ACookieFromBeforePlatformUsersIsChallengedAgain()
    {
        await using var factory = new WebHostFactory(useCookieSignIn: true);
        using var client = factory.CreateHttpsClient();
        using (var signIn = await client.GetAsync(new Uri(CookieSignInStartupFilter.EntraOnlyPath, UriKind.Relative), TestContext.CancellationToken))
        {
            Assert.AreEqual(HttpStatusCode.OK, signIn.StatusCode);
        }

        using var inventory = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, inventory.StatusCode);
        Assert.StartsWith(
            WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/authorize?",
            inventory.Headers.Location!.AbsoluteUri);
    }

    [TestMethod]
    public async Task SigningOutEndsTheUsersOtherSessions()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: FastRevalidation);
        using var signsOut = factory.CreateHttpsClient();
        using var stays = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(signsOut, TestContext.CancellationToken);
        await EntraSignIn.SignInThroughTheCallbackAsync(stays, TestContext.CancellationToken);
        await using var circuit = TestCircuit.Open(factory.Services, await EntraSignIn.ReadSessionUserAsync(stays, TestContext.CancellationToken));
        await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken);
        var signedOut = WhenSignedOut(circuit.Authentication);

        await EntraSignIn.SignOutAsync(signsOut, TestContext.CancellationToken);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken));
        Assert.AreEqual("auth.session_ended", error.Code);
        var state = await signedOut.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
        Assert.IsFalse(state.User.Identity?.IsAuthenticated ?? false);
        using var page = await stays.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.Redirect, page.StatusCode, "The other browser's cookie still opened a page.");
    }

    [TestMethod]
    public async Task ASignInAfterSigningOutWorks()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        await EntraSignIn.SignOutAsync(client, TestContext.CancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(5), TestContext.CancellationToken);

        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        await using var circuit = TestCircuit.Open(factory.Services, await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken));

        var seen = await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken);
        Assert.AreEqual(Guid.Parse(LocalEntra.DefaultObjectId), seen.ObjectId);
    }

    [TestMethod]
    public async Task ASignInWithoutAnAppRoleAddsNoUser()
    {
        using var entra = new LocalEntra { Roles = [] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();

        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        using var inventory = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(0, ((InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>()).Count);
        Assert.AreEqual("/access-denied", inventory.Headers.Location?.AbsolutePath);
    }

    private static Task<AuthenticationState> WhenSignedOut(AuthenticationStateProvider authentication)
    {
        var signedOut = new TaskCompletionSource<AuthenticationState>(TaskCreationOptions.RunContinuationsAsynchronously);
        authentication.AuthenticationStateChanged += state => _ = state.ContinueWith(t => signedOut.TrySetResult(t.Result), TaskScheduler.Default);
        return signedOut.Task;
    }
}
