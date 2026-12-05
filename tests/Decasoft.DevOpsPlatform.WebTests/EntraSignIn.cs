using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.WebUtilities;

namespace Decasoft.DevOpsPlatform.WebTests;

internal static class EntraSignIn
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
}
