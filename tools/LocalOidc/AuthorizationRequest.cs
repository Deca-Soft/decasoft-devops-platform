using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace Decasoft.DevOpsPlatform.Tools.LocalOidc;

internal sealed record AuthorizationRequest(
    string ClientId,
    Uri RedirectUri,
    string ResponseMode,
    string? Scope,
    string? State,
    string? Nonce,
    string? CodeChallenge)
{
    public static readonly string[] ParameterNames =
        ["client_id", "redirect_uri", "response_type", "response_mode", "scope", "state", "nonce", "code_challenge", "code_challenge_method"];

    public static bool TryRead(
        Func<string, string?> parameter,
        LocalOidcSettings settings,
        [NotNullWhen(true)] out AuthorizationRequest? request,
        [NotNullWhen(false)] out string? error)
    {
        request = null;
        var clientId = parameter("client_id");
        if (clientId is null || !string.Equals(clientId, settings.ClientId, StringComparison.OrdinalIgnoreCase))
        {
            error = "client_id is not the client this provider serves (LocalOidc:ClientId).";
        }
        else if (parameter("response_type") != "code")
        {
            error = "response_type must be 'code'.";
        }
        else if (!Uri.TryCreate(parameter("redirect_uri"), UriKind.Absolute, out var redirectUri)
            || (redirectUri.Scheme != Uri.UriSchemeHttps && redirectUri.Scheme != Uri.UriSchemeHttp)
            || !IsLoopback(redirectUri))
        {
            error = "redirect_uri must be an http or https URL on localhost or 127.0.0.1.";
        }
        else if (parameter("response_mode") is { } mode && mode != "query" && mode != "form_post")
        {
            error = "response_mode must be 'query' or 'form_post'.";
        }
        else if (parameter("code_challenge") is not null && parameter("code_challenge_method") != "S256")
        {
            error = "code_challenge_method must be 'S256'.";
        }
        else
        {
            error = null;
            request = new AuthorizationRequest(
                clientId,
                redirectUri,
                parameter("response_mode") ?? "query",
                parameter("scope"),
                parameter("state"),
                parameter("nonce"),
                parameter("code_challenge"));
            return true;
        }

        return false;
    }

    public static bool IsLoopback(Uri uri) =>
        uri.Host == "localhost" || (IPAddress.TryParse(uri.Host, out var address) && address.Equals(IPAddress.Loopback));
}
