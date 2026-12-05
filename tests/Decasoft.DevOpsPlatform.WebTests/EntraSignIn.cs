using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace Decasoft.DevOpsPlatform.WebTests;

internal static partial class EntraSignIn
{
    /// <summary>Signs in through the real /signin-oidc callback and cookie, with no test authentication handler.</summary>
    public static async Task SignInThroughTheCallbackAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var callback = await PostCallbackAsync(client, cancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, callback.StatusCode, await callback.Content.ReadAsStringAsync(cancellationToken));
        Assert.AreEqual("/inventory", callback.Headers.Location!.OriginalString);
    }

    /// <summary>The challenge, then the callback Entra would post; the caller judges the callback's answer.</summary>
    public static async Task<HttpResponseMessage> PostCallbackAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var challenge = await client.GetAsync(new Uri("/inventory", UriKind.Relative), cancellationToken);
        Assert.AreEqual(HttpStatusCode.Redirect, challenge.StatusCode);
        var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            // LocalEntra puts the code back into the token as its nonce (WebHostFactory).
            ["code"] = query["nonce"].ToString(),
            ["state"] = query["state"].ToString(),
        });
        return await client.PostAsync(new Uri("/signin-oidc", UriKind.Relative), form, cancellationToken);
    }

    /// <summary>The user a circuit opened by this client would start with.</summary>
    public static async Task<ClaimsPrincipal> ReadSessionUserAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var claims = await client.GetFromJsonAsync<SessionClaim[]>(new Uri(ClaimsEchoStartupFilter.Path, UriKind.Relative), cancellationToken);
        return SessionClaim.ToPrincipal(claims!);
    }

    /// <summary>Signs out with the form the layout renders, as the browser does.</summary>
    public static async Task SignOutAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var html = await client.GetStringAsync(new Uri("/not-found", UriKind.Relative), cancellationToken);
        var token = AntiforgeryField().Match(html);
        Assert.IsTrue(token.Success, "The layout rendered no sign-out form with an antiforgery token.");

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups["token"].Value),
        });
        using var signOut = await client.PostAsync(new Uri("/authentication/sign-out", UriKind.Relative), form, cancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, signOut.StatusCode);
        Assert.StartsWith(WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/logout?", signOut.Headers.Location!.AbsoluteUri);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"(?<token>[^\"]+)\"")]
    private static partial Regex AntiforgeryField();
}
