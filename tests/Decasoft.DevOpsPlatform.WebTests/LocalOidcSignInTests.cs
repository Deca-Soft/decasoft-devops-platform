using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Security;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// No test authentication handler and no static metadata: only the network between the host and the provider is replaced.
[TestClass]
public sealed partial class LocalOidcSignInTests
{
    private const string RedirectUri = "https://localhost/signin-oidc";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("admin", "Admin")]
    [DataRow("approver", "Approver")]
    [DataRow("requester", "Requester")]
    [DataRow("viewer", "Viewer")]
    [DataRow("backup", "BackupApprover")]
    public async Task ATestUserWithAnAppRoleSignsInThroughTheLocalProviderAndReachesTheInventoryPage(string user, string role)
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();
        await SignInAsync(client, provider, user);

        using var inventory = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        var session = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, inventory.StatusCode);
        Assert.IsTrue(session.IsInRole(role), $"The session of '{user}' does not hold the role {role}.");
    }

    [TestMethod]
    public async Task TheAllRolesTestUserSignsInWithEveryAppRoleAndReachesEachRolesPage()
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();
        await SignInAsync(client, provider, "sebs");

        var session = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);
        Assert.AreEqual("Local All Roles", session.Identity!.Name);
        foreach (var role in AppRoles.All)
        {
            Assert.IsTrue(session.IsInRole(role), $"The session of 'sebs' does not hold the role {role}.");
        }

        foreach (var path in new[] { "/inventory", "/requests", "/approvals", "/projects" })
        {
            using var page = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.CancellationToken);
            Assert.AreEqual(HttpStatusCode.OK, page.StatusCode, $"'sebs' did not reach {path}.");
        }
    }

    [TestMethod]
    public async Task ThePickerListsTheAllRolesTestUserWithEveryAppRole()
    {
        await using var provider = new LocalOidcFactory();
        using var client = provider.CreateProviderClient();

        var page = await client.GetStringAsync(AuthorizeUri(RedirectUri, challenge: null), TestContext.CancellationToken);

        Assert.Contains($"Local All Roles ({string.Join(", ", AppRoles.All)})", page);
    }

    [TestMethod]
    public async Task TheRolelessTestUserSignsInThroughTheLocalProviderAndIsDeniedTheInventoryPage()
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();
        await SignInAsync(client, provider, "roleless");

        using var inventory = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        var session = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, inventory.StatusCode);
        Assert.AreEqual("/access-denied", inventory.Headers.Location!.AbsolutePath);
        Assert.AreEqual("Local Roleless", session.Identity!.Name);
    }

    [TestMethod]
    public async Task TheCodeRedemptionStoresTheUsersTokensInMsalsOwnCache()
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();
        var msalCache = (MemoryCache)factory.Services.GetRequiredKeyedService<IMemoryCache>(SignInTests.MsalTokenCacheKey);

        await SignInAsync(client, provider, "viewer");

        Assert.IsGreaterThan(0, msalCache.Count);
    }

    // Longer than the standard resilience handler's 10 s attempt timeout: a retry there would redeem the code a second time.
    [TestMethod]
    public async Task ASlowTokenResponseIsWaitedForAndTheCodeIsRedeemedOnce()
    {
        await using var provider = new LocalOidcFactory { TokenResponseDelay = TimeSpan.FromSeconds(12) };
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();

        using var callback = await PostSignInCallbackAsync(client, provider, "viewer");

        Assert.HasCount(1, provider.TokenRequests);
        Assert.AreEqual(HttpStatusCode.Redirect, callback.StatusCode, await callback.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.AreEqual("/inventory", callback.Headers.Location!.OriginalString);
    }

    [TestMethod]
    public async Task AnUnavailableTokenEndpointIsCalledAtMostTwiceBySignIn()
    {
        await using var provider = new LocalOidcFactory { TokenEndpointUnavailable = true };
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();

        using var callback = await PostSignInCallbackAsync(client, provider, "viewer");

        Assert.AreEqual("/sign-in-failed", callback.Headers.Location?.OriginalString, "The failed redemption ends on the sign-in-failed page.");
        Assert.Contains(HttpMethod.Post, provider.TokenRequests, "The code redemption never reached the token endpoint, so the count below proves nothing.");
        Assert.IsLessThanOrEqualTo(2, provider.TokenRequests.Count, "MSAL retries a 5xx once; any further request is another layer retrying.");
        Assert.IsEmpty(provider.RefusedCalls, "The sign-in called a host other than the local provider: " + string.Join(", ", provider.RefusedCalls));
    }

    [TestMethod]
    [DataRow("nonce-of-no-sign-in")]
    [DataRow(null)]
    public async Task AnIdTokenWhoseNonceMatchesNoNonceCookieSignsNobodyIn(string? providerNonce)
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();

        using var callback = await PostSignInCallbackAsync(client, provider, "admin", new Dictionary<string, string?> { ["nonce"] = providerNonce });

        await AssertNobodySignedInAsync(client, provider, callback);
    }

    [TestMethod]
    public async Task AnIdTokenCarryingTheNonceOfAnotherBrowsersSignInSignsNobodyIn()
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();
        using var otherBrowser = factory.CreateHttpsClient();
        using var otherChallenge = await otherBrowser.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        var otherNonce = QueryHelpers.ParseQuery(otherChallenge.Headers.Location!.Query)["nonce"].ToString();
        Assert.IsFalse(string.IsNullOrEmpty(otherNonce), "The other browser's challenge carried no nonce.");

        using var callback = await PostSignInCallbackAsync(client, provider, "admin", new Dictionary<string, string?> { ["nonce"] = otherNonce });

        await AssertNobodySignedInAsync(client, provider, callback);
    }

    [TestMethod]
    public async Task TheNonceTheHostSentSignsInThroughTheLocalProvider()
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();

        await SignInAsync(client, provider, "admin");
        using var inventory = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, inventory.StatusCode);
    }

    [TestMethod]
    public async Task TheSignInChallengeSendsAnS256CodeChallenge()
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();

        using var challenge = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);

        Assert.AreEqual("S256", query["code_challenge_method"].ToString());
        Assert.AreEqual(43, query["code_challenge"].ToString().Length, "A base64url SHA-256 hash is 43 characters.");
    }

    [TestMethod]
    public async Task TheLocalProviderRedeemsACodeOnlyOnce()
    {
        await using var provider = new LocalOidcFactory();
        using var client = provider.CreateProviderClient();
        var (verifier, challenge) = NewPkcePair();
        var code = await AuthorizeAsync(client, "viewer", challenge);

        using var first = await RedeemAsync(client, code, verifier);
        using var second = await RedeemAsync(client, code, verifier);

        Assert.AreEqual(HttpStatusCode.OK, first.StatusCode, await first.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.AreEqual(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.AreEqual("invalid_grant", await ReadErrorAsync(second));
    }

    [TestMethod]
    public async Task TheLocalProviderRefusesAVerifierThatDoesNotMatchTheChallenge()
    {
        await using var provider = new LocalOidcFactory();
        using var client = provider.CreateProviderClient();
        var (_, challenge) = NewPkcePair();
        var (otherVerifier, _) = NewPkcePair();
        var code = await AuthorizeAsync(client, "viewer", challenge);

        using var response = await RedeemAsync(client, code, otherVerifier);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual("invalid_grant", await ReadErrorAsync(response));
    }

    [TestMethod]
    [DataRow(299, HttpStatusCode.OK)]
    [DataRow(300, HttpStatusCode.BadRequest)]
    public async Task TheLocalProviderRedeemsACodeOnlyWithinFiveMinutes(int secondsLater, HttpStatusCode expected)
    {
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-05T10:00:00Z", CultureInfo.InvariantCulture));
        await using var provider = new LocalOidcFactory(timeProvider: time);
        using var client = provider.CreateProviderClient();
        var (verifier, challenge) = NewPkcePair();
        var code = await AuthorizeAsync(client, "viewer", challenge);
        time.Advance(TimeSpan.FromSeconds(secondsLater));

        using var response = await RedeemAsync(client, code, verifier);

        Assert.AreEqual(expected, response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    [DataRow("client_id", "00000000-0000-0000-0000-00000000c1d0")]
    [DataRow("client_id", null)]
    [DataRow("client_secret", null)]
    [DataRow("client_secret", "")]
    public async Task TheLocalProviderRefusesAnotherClientOrOneWithoutACredential(string field, string? value)
    {
        await using var provider = new LocalOidcFactory();
        using var client = provider.CreateProviderClient();
        var (verifier, challenge) = NewPkcePair();
        var code = await AuthorizeAsync(client, "viewer", challenge);

        using var response = await RedeemAsync(client, code, verifier, new Dictionary<string, string?> { [field] = value });

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.AreEqual("invalid_client", await ReadErrorAsync(response));
    }

    [TestMethod]
    public async Task TheLocalProviderRefusesARedirectUriOtherThanTheAuthorizedOne()
    {
        await using var provider = new LocalOidcFactory();
        using var client = provider.CreateProviderClient();
        var (verifier, challenge) = NewPkcePair();
        var code = await AuthorizeAsync(client, "viewer", challenge);

        using var response = await RedeemAsync(client, code, verifier, new Dictionary<string, string?> { ["redirect_uri"] = "https://localhost/other" });

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual("invalid_grant", await ReadErrorAsync(response));
    }

    [TestMethod]
    public async Task ThePickerPageEncodesTheValuesOfTheRequest()
    {
        const string hostileState = "\"><script>alert(1)</script><input name=\"user\" value=\"admin";
        await using var provider = new LocalOidcFactory();
        using var client = provider.CreateProviderClient();

        var page = await client.GetStringAsync(AuthorizeUri(RedirectUri, challenge: null, state: hostileState), TestContext.CancellationToken);
        var (_, fields) = ReadForm(page);

        Assert.DoesNotContain("<script>", page);
        Assert.AreEqual(hostileState, fields["state"]);
        Assert.IsFalse(fields.ContainsKey("user"), "The state value added a field to the picker form.");
    }

    [TestMethod]
    [DataRow("https://sign-in.example.invalid/signin-oidc")]
    [DataRow("https://10.0.0.5/signin-oidc")]
    [DataRow("/signin-oidc")]
    public async Task TheLocalProviderRefusesARedirectOutsideThisMachine(string redirectUri)
    {
        await using var provider = new LocalOidcFactory();
        using var client = provider.CreateProviderClient();

        using var response = await client.GetAsync(AuthorizeUri(redirectUri, challenge: null), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    [DataRow("Production")]
    [DataRow("Testing")]
    public void TheLocalProviderRefusesToStartOutsideDevelopment(string environment)
    {
        using var provider = new LocalOidcFactory(environment);

        var exception = Assert.Throws<InvalidOperationException>(() => provider.CreateProviderClient());

        Assert.Contains("runs only in Development", exception.Message);
    }

    /// <summary>What a browser does: follow the challenge, pick the user, post the form_post page back to the app.</summary>
    private async Task SignInAsync(HttpClient client, LocalOidcFactory provider, string user)
    {
        using var callback = await PostSignInCallbackAsync(client, provider, user);

        Assert.AreEqual(HttpStatusCode.Redirect, callback.StatusCode, await callback.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.AreEqual("/inventory", callback.Headers.Location!.OriginalString);
        Assert.IsEmpty(provider.RefusedCalls, "The sign-in called a host other than the local provider: " + string.Join(", ", provider.RefusedCalls));
    }

    private async Task AssertNobodySignedInAsync(HttpClient client, LocalOidcFactory provider, HttpResponseMessage callback)
    {
        using var session = await client.GetAsync(new Uri(ClaimsEchoStartupFilter.Path, UriKind.Relative), TestContext.CancellationToken);
        using var inventory = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.Contains(HttpMethod.Post, provider.TokenRequests, "The code was never redeemed, so the refusal says nothing about the redeemed token.");
        Assert.AreEqual("/sign-in-failed", callback.Headers.Location?.OriginalString);
        Assert.AreEqual(HttpStatusCode.Unauthorized, session.StatusCode, "No session cookie was issued.");
        Assert.AreEqual(HttpStatusCode.Redirect, inventory.StatusCode);
        Assert.StartsWith(provider.TenantRoot + "/oauth2/v2.0/authorize?", inventory.Headers.Location!.AbsoluteUri);
    }

    private async Task<HttpResponseMessage> PostSignInCallbackAsync(
        HttpClient client, LocalOidcFactory provider, string user, IReadOnlyDictionary<string, string?>? authorizationChanges = null, string startPath = "/inventory")
    {
        var cancellationToken = TestContext.CancellationToken;
        using var providerClient = provider.CreateProviderClient();

        using var challenge = await client.GetAsync(new Uri(startPath, UriKind.Relative), cancellationToken);
        Assert.AreEqual(HttpStatusCode.Redirect, challenge.StatusCode);
        Assert.StartsWith(provider.TenantRoot + "/oauth2/v2.0/authorize?", challenge.Headers.Location!.AbsoluteUri);

        var picker = await providerClient.GetStringAsync(challenge.Headers.Location, cancellationToken);
        var (pickerAction, pickerFields) = ReadForm(picker);
        pickerFields["user"] = user;
        foreach (var (name, value) in authorizationChanges ?? new Dictionary<string, string?>())
        {
            if (value is null)
            {
                pickerFields.Remove(name);
            }
            else
            {
                pickerFields[name] = value;
            }
        }

        using var pickerForm = new FormUrlEncodedContent(pickerFields);
        using var picked = await providerClient.PostAsync(new Uri(pickerAction, UriKind.Relative), pickerForm, cancellationToken);
        var formPost = await picked.Content.ReadAsStringAsync(cancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, picked.StatusCode, formPost);

        var (callbackAction, callbackFields) = ReadForm(formPost);
        using var callbackForm = new FormUrlEncodedContent(callbackFields);
        return await client.PostAsync(new Uri(callbackAction), callbackForm, cancellationToken);
    }

    private async Task<string> AuthorizeAsync(HttpClient client, string user, string challenge)
    {
        var picker = await client.GetStringAsync(AuthorizeUri(RedirectUri, challenge), TestContext.CancellationToken);
        var (action, fields) = ReadForm(picker);
        fields["user"] = user;
        using var form = new FormUrlEncodedContent(fields);
        using var picked = await client.PostAsync(new Uri(action, UriKind.Relative), form, TestContext.CancellationToken);
        var (_, callbackFields) = ReadForm(await picked.Content.ReadAsStringAsync(TestContext.CancellationToken));
        return callbackFields["code"];
    }

    private async Task<HttpResponseMessage> RedeemAsync(HttpClient client, string code, string verifier, IReadOnlyDictionary<string, string?>? changes = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = WebHostFactory.ClientId,
            ["client_secret"] = "any",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
            ["code_verifier"] = verifier,
        };
        foreach (var (name, value) in changes ?? new Dictionary<string, string?>())
        {
            if (value is null)
            {
                fields.Remove(name);
            }
            else
            {
                fields[name] = value;
            }
        }

        using var form = new FormUrlEncodedContent(fields);
        return await client.PostAsync(new Uri(LocalOidcFactory.TenantPath + "/oauth2/v2.0/token", UriKind.Relative), form, TestContext.CancellationToken);
    }

    private async Task<string?> ReadErrorAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.CancellationToken));
        return json.RootElement.GetProperty("error").GetString();
    }

    private static Uri AuthorizeUri(string redirectUri, string? challenge, string state = "state-1")
    {
        var parameters = new Dictionary<string, string?>
        {
            ["client_id"] = WebHostFactory.ClientId,
            ["response_type"] = "code",
            ["response_mode"] = "form_post",
            ["redirect_uri"] = redirectUri,
            ["scope"] = "openid profile",
            ["state"] = state,
            ["nonce"] = "nonce-1",
        };
        if (challenge is not null)
        {
            parameters["code_challenge"] = challenge;
            parameters["code_challenge_method"] = "S256";
        }

        return new Uri(QueryHelpers.AddQueryString(LocalOidcFactory.TenantPath + "/oauth2/v2.0/authorize", parameters), UriKind.Relative);
    }

    private static (string Verifier, string Challenge) NewPkcePair()
    {
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    private static (string Action, Dictionary<string, string> Fields) ReadForm(string html)
    {
        var form = FormTag().Match(html);
        Assert.IsTrue(form.Success, "The page has no form to post: " + html);
        var fields = HiddenInput().Matches(html).ToDictionary(
            input => WebUtility.HtmlDecode(input.Groups["name"].Value),
            input => WebUtility.HtmlDecode(input.Groups["value"].Value));
        return (WebUtility.HtmlDecode(form.Groups["action"].Value), fields);
    }

    [GeneratedRegex("<form method=\"post\" action=\"(?<action>[^\"]*)\">")]
    private static partial Regex FormTag();

    [GeneratedRegex("<input type=\"hidden\" name=\"(?<name>[^\"]*)\" value=\"(?<value>[^\"]*)\">")]
    private static partial Regex HiddenInput();
}
