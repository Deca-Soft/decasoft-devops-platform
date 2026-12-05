using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace Decasoft.DevOpsPlatform.WebTests;

// Signs in through tools/LocalOidc and the real Microsoft.Identity.Web path: challenge, user picker, form_post,
// MSAL code redemption, id_token validation and session cookie. No test authentication handler, no static metadata.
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
        var cancellationToken = TestContext.CancellationToken;
        using var providerClient = provider.CreateProviderClient();

        using var challenge = await client.GetAsync(new Uri("/inventory", UriKind.Relative), cancellationToken);
        Assert.AreEqual(HttpStatusCode.Redirect, challenge.StatusCode);
        Assert.StartsWith(LocalOidcFactory.TenantRoot + "/oauth2/v2.0/authorize?", challenge.Headers.Location!.AbsoluteUri);

        var picker = await providerClient.GetStringAsync(challenge.Headers.Location, cancellationToken);
        var (pickerAction, pickerFields) = ReadForm(picker);
        pickerFields["user"] = user;
        using var pickerForm = new FormUrlEncodedContent(pickerFields);
        using var picked = await providerClient.PostAsync(new Uri(pickerAction, UriKind.Relative), pickerForm, cancellationToken);
        var formPost = await picked.Content.ReadAsStringAsync(cancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, picked.StatusCode, formPost);

        var (callbackAction, callbackFields) = ReadForm(formPost);
        using var callbackForm = new FormUrlEncodedContent(callbackFields);
        using var callback = await client.PostAsync(new Uri(callbackAction), callbackForm, cancellationToken);
        Assert.AreEqual(HttpStatusCode.Redirect, callback.StatusCode, await callback.Content.ReadAsStringAsync(cancellationToken));
        Assert.AreEqual("/inventory", callback.Headers.Location!.OriginalString);
        Assert.IsEmpty(provider.RefusedCalls, "The sign-in called a host other than the local provider: " + string.Join(", ", provider.RefusedCalls));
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

    private async Task<HttpResponseMessage> RedeemAsync(HttpClient client, string code, string verifier)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = WebHostFactory.ClientId,
            ["client_secret"] = "any",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
            ["code_verifier"] = verifier,
        });
        return await client.PostAsync(new Uri(LocalOidcFactory.TenantRoot + "/oauth2/v2.0/token"), form, TestContext.CancellationToken);
    }

    private async Task<string?> ReadErrorAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.CancellationToken));
        return json.RootElement.GetProperty("error").GetString();
    }

    private static Uri AuthorizeUri(string redirectUri, string? challenge)
    {
        var parameters = new Dictionary<string, string?>
        {
            ["client_id"] = WebHostFactory.ClientId,
            ["response_type"] = "code",
            ["response_mode"] = "form_post",
            ["redirect_uri"] = redirectUri,
            ["scope"] = "openid profile",
            ["state"] = "state-1",
            ["nonce"] = "nonce-1",
        };
        if (challenge is not null)
        {
            parameters["code_challenge"] = challenge;
            parameters["code_challenge_method"] = "S256";
        }

        return new Uri(QueryHelpers.AddQueryString(LocalOidcFactory.TenantRoot + "/oauth2/v2.0/authorize", parameters));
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
