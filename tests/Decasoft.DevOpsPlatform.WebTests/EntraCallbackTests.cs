using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace Decasoft.DevOpsPlatform.WebTests;

// Signs in through the real /signin-oidc callback and cookie, with no test authentication handler.
[TestClass]
public sealed partial class EntraCallbackTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("Requester")]
    [DataRow("Approver")]
    [DataRow("BackupApprover")]
    [DataRow("Viewer")]
    [DataRow("Admin")]
    public async Task AnEntraUserWithAnAppRoleReachesTheInventoryPage(string role)
    {
        using var entra = new LocalEntra { Roles = [role] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();
        await SignInThroughTheCallbackAsync(client, entra);

        using var response = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    public async Task TheLayoutShowsTheEntraUserAndTheSignOutForm()
    {
        using var entra = new LocalEntra { Roles = ["Requester"], Name = "Entra Requester" };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();
        await SignInThroughTheCallbackAsync(client, entra);

        var html = await client.GetStringAsync(new Uri("/not-found", UriKind.Relative), TestContext.CancellationToken);

        Assert.Contains(entra.Name, html);
        Assert.Contains("action=\"/authentication/sign-out\"", html);
    }

    [TestMethod]
    public async Task AnEntraUserWithoutAnAppRoleSeesAccessDeniedWithTheirNameAndSignOut()
    {
        using var entra = new LocalEntra { Roles = [], Name = "No Role User" };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();
        await SignInThroughTheCallbackAsync(client, entra);

        using var inventory = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        var html = await client.GetStringAsync(inventory.Headers.Location!, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, inventory.StatusCode);
        Assert.AreEqual("/access-denied", inventory.Headers.Location!.AbsolutePath);
        Assert.Contains(entra.Name, html);
        Assert.Contains("action=\"/authentication/sign-out\"", html);
    }

    [TestMethod]
    public async Task AnEntraUserWithoutAnAppRoleCanSignOutFromAccessDenied()
    {
        using var entra = new LocalEntra { Roles = [] };
        await using var factory = new WebHostFactory(localEntra: entra);
        using var client = factory.CreateHttpsClient();
        await SignInThroughTheCallbackAsync(client, entra);
        var html = await client.GetStringAsync(new Uri("/access-denied", UriKind.Relative), TestContext.CancellationToken);
        var token = AntiforgeryField().Match(html);
        Assert.IsTrue(token.Success, "The access-denied page rendered no sign-out form with an antiforgery token.");

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups["token"].Value),
        });
        using var signOut = await client.PostAsync(new Uri("/authentication/sign-out", UriKind.Relative), form, TestContext.CancellationToken);
        using var afterSignOut = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, signOut.StatusCode);
        Assert.StartsWith(
            WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/logout?",
            signOut.Headers.Location!.AbsoluteUri);
        Assert.IsTrue(
            signOut.Headers.TryGetValues("Set-Cookie", out var cookies)
                && cookies.Any(cookie => cookie.StartsWith(".AspNetCore.Cookies=;", StringComparison.Ordinal) && cookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.Ordinal)),
            "Sign-out did not clear the session cookie.");
        Assert.AreEqual(HttpStatusCode.Redirect, afterSignOut.StatusCode);
        Assert.StartsWith(
            WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/authorize?",
            afterSignOut.Headers.Location!.AbsoluteUri);
    }

    [TestMethod]
    public async Task SigningOutStillNeedsASession()
    {
        await using var factory = new WebHostFactory();
        using var client = factory.CreateHttpsClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>());

        using var signOut = await client.PostAsync(new Uri("/authentication/sign-out", UriKind.Relative), form, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, signOut.StatusCode);
        Assert.StartsWith(
            WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/authorize?",
            signOut.Headers.Location!.AbsoluteUri);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"(?<token>[^\"]+)\"")]
    private static partial Regex AntiforgeryField();

    private async Task SignInThroughTheCallbackAsync(HttpClient client, LocalEntra entra)
    {
        using var challenge = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.Redirect, challenge.StatusCode);
        var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        entra.Nonce = query["nonce"].ToString();

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["code"] = "local-authorization-code",
            ["state"] = query["state"].ToString(),
        });
        using var callback = await client.PostAsync(new Uri("/signin-oidc", UriKind.Relative), form, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, callback.StatusCode, await callback.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.AreEqual("/inventory", callback.Headers.Location!.OriginalString);
    }
}
