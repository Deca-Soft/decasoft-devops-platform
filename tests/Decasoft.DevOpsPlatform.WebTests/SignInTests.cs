using System.Net;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.TestAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web.TokenCacheProviders.InMemory;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed partial class SignInTests
{
    internal const string MsalTokenCacheKey = "msal-token-cache";

    private const string AuthorizeEndpoint =
        WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/authorize";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task WithoutASessionInventoryRedirectsToTheEntraAuthorizeEndpoint()
    {
        await using var factory = new WebHostFactory();
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.AbsoluteUri;
        Assert.StartsWith(AuthorizeEndpoint + "?", location);
        Assert.Contains("client_id=" + WebHostFactory.ClientId, location);
        Assert.Contains("response_type=code", location);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString("https://localhost/signin-oidc"), location);
    }

    [TestMethod]
    public async Task TheSignInRedirectAsksForNoOfflineAccess()
    {
        await using var factory = new WebHostFactory();
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var scopes = QueryHelpers.ParseQuery(response.Headers.Location!.Query)["scope"].ToString().Split(' ');
        Assert.Contains("openid", scopes);
        Assert.DoesNotContain("offline_access", scopes);
    }

    [TestMethod]
    public void TheTokensMsalKeepsAfterSignInAreBoundedInSizeAndTimeInACacheOfTheirOwn()
    {
        using var factory = new WebHostFactory();

        var tokenCache = factory.Services.GetRequiredService<IOptions<MsalMemoryTokenCacheOptions>>().Value;
        var sharedCache = factory.Services.GetRequiredService<IOptions<MemoryCacheOptions>>().Value;
        var msalCache = factory.Services.GetRequiredKeyedService<IMemoryCache>(MsalTokenCacheKey);

        Assert.IsLessThanOrEqualTo(TimeSpan.FromHours(1), tokenCache.AbsoluteExpirationRelativeToNow, "Entra access tokens live about an hour; nothing reads them after sign-in.");
        Assert.IsNull(sharedCache.SizeLimit, "A size limit on the app-wide cache makes every later entry without a size throw.");
        Assert.Throws<InvalidOperationException>(() => msalCache.Set("unsized", new object()), "Only a size-limited cache refuses an entry without a size.");
    }

    [TestMethod]
    public async Task ASignedInUserGetsTheInventoryPage()
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true);
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    public async Task TheLayoutShowsTheSignedInUserAndAProtectedSignOutForm()
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true);
        using var client = factory.CreateHttpsClient();

        var html = await client.GetStringAsync(new Uri("/not-found", UriKind.Relative), TestContext.CancellationToken);

        Assert.Contains(TestAuthenticationHandler.UserName, html);
        Assert.Contains("action=\"/authentication/sign-out\"", html);
        Assert.IsTrue(AntiforgeryField().IsMatch(html), "The sign-out form carries no antiforgery token.");
    }

    [TestMethod]
    public void SignInTakesRolesAndNameFromTheEntraRolesAndNameClaims()
    {
        using var factory = new WebHostFactory();

        var options = factory.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);

        Assert.AreEqual("roles", options.TokenValidationParameters.RoleClaimType);
        Assert.AreEqual("name", options.TokenValidationParameters.NameClaimType);
        Assert.AreEqual("code", options.ResponseType);
    }

    [TestMethod]
    public async Task SigningOutWithAnAntiforgeryTokenEndsTheSession()
    {
        await using var factory = new WebHostFactory(useCookieSignIn: true);
        using var client = factory.CreateHttpsClient();
        await SignInWithCookieAsync(client);
        var token = await ReadSignOutTokenAsync(client);
        using (var signedIn = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken))
        {
            Assert.AreEqual(HttpStatusCode.OK, signedIn.StatusCode);
        }

        using var signOut = await PostSignOutAsync(client, token);
        using var afterSignOut = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, signOut.StatusCode);
        Assert.StartsWith(
            WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/logout?",
            signOut.Headers.Location!.AbsoluteUri);
        Assert.AreEqual(HttpStatusCode.Redirect, afterSignOut.StatusCode);
        Assert.StartsWith(AuthorizeEndpoint + "?", afterSignOut.Headers.Location!.AbsoluteUri);
    }

    [TestMethod]
    public async Task SigningOutWithoutAnAntiforgeryTokenIsRefusedAndKeepsTheSession()
    {
        await using var factory = new WebHostFactory(useCookieSignIn: true);
        using var client = factory.CreateHttpsClient();
        await SignInWithCookieAsync(client);

        using var signOut = await PostSignOutAsync(client, token: null);
        using var afterSignOut = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.BadRequest, signOut.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, afterSignOut.StatusCode);
    }

    private async Task SignInWithCookieAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri(CookieSignInStartupFilter.Path, UriKind.Relative), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<string> ReadSignOutTokenAsync(HttpClient client)
    {
        var html = await client.GetStringAsync(new Uri("/not-found", UriKind.Relative), TestContext.CancellationToken);
        Assert.Contains(CookieSignInStartupFilter.UserName, html);
        var match = AntiforgeryField().Match(html);
        Assert.IsTrue(match.Success, "The layout rendered no sign-out form with an antiforgery token.");
        return WebUtility.HtmlDecode(match.Groups["token"].Value);
    }

    private async Task<HttpResponseMessage> PostSignOutAsync(HttpClient client, string? token)
    {
        var fields = token is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
        using var form = new FormUrlEncodedContent(fields);
        return await client.PostAsync(new Uri("/authentication/sign-out", UriKind.Relative), form, TestContext.CancellationToken);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"(?<token>[^\"]+)\"")]
    private static partial Regex AntiforgeryField();
}
