using System.Linq.Expressions;
using System.Net;
using System.Security.Claims;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// Forged claims, old cookies, sign-out and roleless accounts, through the real callback, cookie and runner; the user
// store is in memory (the SQL-backed versions are in IntegrationTests.UserSignInTests).
[TestClass]
public sealed class SessionSecurityTests
{
    private static readonly Dictionary<string, string> FastRevalidation = new() { ["Session:RevalidationInterval"] = "00:00:00.200" };

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ATokenWhoseNonceMatchesNoNonceCookieSignsNobodyInAndAddsNoUser()
    {
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();

        using var callback = await EntraSignIn.PostCallbackAsync(client, TestContext.CancellationToken, tokenNonce: "nonce-of-no-sign-in");
        using var session = await client.GetAsync(new Uri(ClaimsEchoStartupFilter.Path, UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual("/sign-in-failed", callback.Headers.Location?.OriginalString);
        Assert.AreEqual(HttpStatusCode.Unauthorized, session.StatusCode, "No session cookie was issued.");
        Assert.AreEqual(0, ((InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>()).Count);
    }

    // The host asks for the code alone, so a callback that also carries an id_token did not come from that request.
    [TestMethod]
    public async Task AnIdTokenPostedWithTheCodeSignsNobodyInAndAddsNoUser()
    {
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();

        using var callback = await EntraSignIn.PostCallbackAsync(
            client, TestContext.CancellationToken, authorizationIdToken: entra.CreateIdToken("nonce-of-no-sign-in"));
        using var session = await client.GetAsync(new Uri(ClaimsEchoStartupFilter.Path, UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual("/sign-in-failed", callback.Headers.Location?.OriginalString);
        Assert.AreEqual(HttpStatusCode.Unauthorized, session.StatusCode, "No session cookie was issued.");
        Assert.AreEqual(0, ((InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>()).Count);
    }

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
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, sessionUser, TestContext.CancellationToken);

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
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, await EntraSignIn.ReadSessionUserAsync(stays, TestContext.CancellationToken), TestContext.CancellationToken);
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
    public async Task ASignInAfterSigningOutWorksEvenWithinTheSameMillisecond()
    {
        var now = DateTimeOffset.UtcNow;
        var time = new FakeTimeProvider(new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMillisecond), TimeSpan.Zero).AddMicroseconds(400));
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, timeProvider: time);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        await EntraSignIn.SignOutAsync(client, TestContext.CancellationToken);
        time.Advance(TimeSpan.FromMicroseconds(300));

        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken), TestContext.CancellationToken);

        var seen = await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken);
        Assert.AreEqual(Guid.Parse(LocalEntra.DefaultObjectId), seen.ObjectId);
    }

    [TestMethod]
    public async Task ASessionIssuedAtTheMomentOfSigningOutIsEnded()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, timeProvider: time);
        using var signsOut = factory.CreateHttpsClient();
        using var sameMoment = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(signsOut, TestContext.CancellationToken);
        await EntraSignIn.SignInThroughTheCallbackAsync(sameMoment, TestContext.CancellationToken);

        await EntraSignIn.SignOutAsync(signsOut, TestContext.CancellationToken);

        using var page = await sameMoment.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.Redirect, page.StatusCode, "Signing out ends every session begun at or before it.");
    }

    [TestMethod]
    public async Task ATokenWithTwoObjectIdClaimsSignsNobodyInAndAddsNoUser()
    {
        using var entra = new LocalEntra { Roles = ["Admin"] };
        entra.ExtraClaims["OID"] = Guid.NewGuid().ToString();
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();

        using var callback = await EntraSignIn.PostCallbackAsync(client, TestContext.CancellationToken);
        using var session = await client.GetAsync(new Uri(ClaimsEchoStartupFilter.Path, UriKind.Relative), TestContext.CancellationToken);

        Assert.AreNotEqual("/inventory", callback.Headers.Location?.OriginalString);
        Assert.AreEqual(HttpStatusCode.Unauthorized, session.StatusCode, "No session cookie was issued.");
        Assert.AreEqual(0, ((InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>()).Count);
    }

    [TestMethod]
    [DataRow("Roles", "Admin")]
    [DataRow("ROLES", "Admin")]
    [DataRow("Oid", "00000000-0000-0000-0000-000000000003")]
    [DataRow("Name", "Someone Else")]
    public async Task ATokenWithClaimTypesThatDifferOnlyInCaseSignsNobodyIn(string claimType, string value)
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        entra.ExtraClaims[claimType] = value;
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();

        using var callback = await EntraSignIn.PostCallbackAsync(client, TestContext.CancellationToken);
        using var session = await client.GetAsync(new Uri(ClaimsEchoStartupFilter.Path, UriKind.Relative), TestContext.CancellationToken);

        Assert.AreNotEqual("/inventory", callback.Headers.Location?.OriginalString);
        Assert.AreEqual(HttpStatusCode.Unauthorized, session.StatusCode, "No session cookie was issued.");
        Assert.AreEqual(0, ((InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>()).Count);
    }

    [TestMethod]
    [DataRow(null, "Requester", "OID", "00000000-0000-0000-0000-000000000003")]
    [DataRow(LocalEntra.DefaultObjectId, null, "Roles", "Admin")]
    public async Task ATokenWhosePlatformClaimIsMiscasedSignsNobodyIn(string? objectId, string? role, string claimType, string value)
    {
        using var entra = new LocalEntra { ObjectId = objectId, Roles = role is null ? [] : [role] };
        entra.ExtraClaims[claimType] = value;
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();

        using var callback = await EntraSignIn.PostCallbackAsync(client, TestContext.CancellationToken);
        using var session = await client.GetAsync(new Uri(ClaimsEchoStartupFilter.Path, UriKind.Relative), TestContext.CancellationToken);

        Assert.AreNotEqual("/inventory", callback.Headers.Location?.OriginalString);
        Assert.AreEqual(HttpStatusCode.Unauthorized, session.StatusCode, "No session cookie was issued.");
        Assert.AreEqual(0, ((InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>()).Count);
    }

    [TestMethod]
    [DataRow("/not-found")]
    [DataRow("/access-denied")]
    [DataRow("/Error")]
    [DataRow("/does-not-exist")]
    public async Task AnEndedSessionOnAnAnonymousPageShowsNoSignOutFormAndLosesItsCookie(string path)
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var signsOut = factory.CreateHttpsClient();
        using var ended = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(signsOut, TestContext.CancellationToken);
        await EntraSignIn.SignInThroughTheCallbackAsync(ended, TestContext.CancellationToken);
        await EntraSignIn.SignOutAsync(signsOut, TestContext.CancellationToken);

        using var page = await ended.GetAsync(new Uri(path, UriKind.Relative), TestContext.CancellationToken);
        var html = await page.Content.ReadAsStringAsync(TestContext.CancellationToken);

        Assert.DoesNotContain("action=\"/authentication/sign-out\"", html);
        Assert.IsTrue(EntraSignIn.ClearsTheSessionCookie(page), "The ended session's cookie was not cleared.");
    }

    [TestMethod]
    public async Task SigningOutWithAnEndedSessionClearsTheCookieAndGoesToTheEntraLogout()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var signsOut = factory.CreateHttpsClient();
        using var ended = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(signsOut, TestContext.CancellationToken);
        await EntraSignIn.SignInThroughTheCallbackAsync(ended, TestContext.CancellationToken);
        using var formRenderedWhileOpen = await EntraSignIn.SignOutFormAsync(ended, TestContext.CancellationToken);
        await EntraSignIn.SignOutAsync(signsOut, TestContext.CancellationToken);

        using var signOut = await EntraSignIn.PostSignOutAsync(ended, formRenderedWhileOpen, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, signOut.StatusCode);
        Assert.StartsWith(WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/logout?", signOut.Headers.Location!.AbsoluteUri);
        Assert.IsTrue(EntraSignIn.ClearsTheSessionCookie(signOut), "Sign-out did not clear the session cookie.");
    }

    [TestMethod]
    public async Task ASignOutWhoseRevokeFailsStillClearsTheCookieAndGoesToTheEntraLogout()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(
            localEntra: entra,
            configureServices: services =>
            {
                services.RemoveAll<IUserRepository>();
                services.AddSingleton<IUserRepository>(new RevokeFails(new InMemoryUserRepository()));
            });
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        using var form = await EntraSignIn.SignOutFormAsync(client, TestContext.CancellationToken);

        using var signOut = await EntraSignIn.PostSignOutAsync(client, form, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, signOut.StatusCode);
        Assert.StartsWith(WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/logout?", signOut.Headers.Location!.AbsoluteUri);
        Assert.IsTrue(EntraSignIn.ClearsTheSessionCookie(signOut), "Sign-out did not clear the session cookie.");
    }

    [TestMethod]
    [DataRow("/app.css")]
    [DataRow("/_framework/blazor.web.js")]
    public async Task AStaticAssetWithASessionCookieReadsNoUser(string path)
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        var users = (InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>();
        var before = users.ReadsById;

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(0, users.ReadsById - before);
    }

    [TestMethod]
    [DataRow("GET", "/")]
    [DataRow("GET", "/not-found")]
    [DataRow("GET", "/access-denied")]
    [DataRow("GET", "/signed-out")]
    [DataRow("POST", "/_blazor/negotiate?negotiateVersion=1")]
    public async Task APageOrTheCircuitHubWithASessionCookieChecksTheSessionOnce(string method, string path)
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        var users = (InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>();
        var before = users.ReadsById;
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));

        using var response = await client.SendAsync(request, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(1, users.ReadsById - before);
    }

    [TestMethod]
    public async Task SigningOutChecksTheSessionFirst()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        using var form = await EntraSignIn.SignOutFormAsync(client, TestContext.CancellationToken);
        var users = (InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>();
        var before = users.ReadsById;

        using var signOut = await EntraSignIn.PostSignOutAsync(client, form, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, signOut.StatusCode);
        Assert.AreEqual(1, users.ReadsById - before);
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

    [TestMethod]
    public async Task ASignInWithoutAnAppRoleClearsTheRolesThePersonsEarlierSignInStored()
    {
        using var entra = new LocalEntra { Roles = ["Approver"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        var users = (InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>();
        var objectId = Guid.Parse(LocalEntra.DefaultObjectId);
        using (var approver = factory.CreateHttpsClient())
        {
            await EntraSignIn.SignInThroughTheCallbackAsync(approver, TestContext.CancellationToken);
        }

        var stored = await users.FindByObjectIdAsync(objectId, u => u.RolesAtLastSignIn, TestContext.CancellationToken);
        entra.Roles = [];
        using var roleless = factory.CreateHttpsClient();

        await EntraSignIn.SignInThroughTheCallbackAsync(roleless, TestContext.CancellationToken);

        Assert.AreEqual(UserRoles.Approver, stored, "Arranged: the first sign-in stored its role.");
        Assert.AreEqual(UserRoles.None, await users.FindByObjectIdAsync(objectId, u => u.RolesAtLastSignIn, TestContext.CancellationToken));
        Assert.AreEqual(1, users.Count);
    }

    private sealed class RevokeFails(IUserRepository inner) : IUserRepository
    {
        public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            inner.FindByObjectIdAsync(objectId, selector, cancellationToken);

        public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            inner.FindByIdAsync(userId, selector, cancellationToken);

        public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The database is unavailable.");

        public void Add(User user) => inner.Add(user);

        public Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken) =>
            inner.ListIdsSignedInWithAnyAsync(roles, maxCount, cancellationToken);
    }

    private static Task<AuthenticationState> WhenSignedOut(AuthenticationStateProvider authentication)
    {
        var signedOut = new TaskCompletionSource<AuthenticationState>(TaskCreationOptions.RunContinuationsAsynchronously);
        authentication.AuthenticationStateChanged += state => _ = state.ContinueWith(t => signedOut.TrySetResult(t.Result), TaskScheduler.Default);
        return signedOut.Task;
    }
}
