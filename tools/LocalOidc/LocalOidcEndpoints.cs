using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace Decasoft.DevOpsPlatform.Tools.LocalOidc;

// Paths and token shape copy Entra ID's v2 endpoints: Microsoft.Identity.Web's issuer check reads Entra-style v2 metadata and needs tid.
internal static class LocalOidcEndpoints
{
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);

    // A verification without a second factor, as Entra ID reports one: amr without mfa (docs/12 "Sign-in and step-up verification").
    private const string SecondFactorField = "second_factor";
    private const string SkipSecondFactor = "skip";

    public static void MapLocalOidcEndpoints(this WebApplication app, string tenantId)
    {
        var tenantPath = "/" + tenantId;
        app.MapGet(tenantPath + "/v2.0/.well-known/openid-configuration", Discovery);
        app.MapGet(tenantPath + "/discovery/v2.0/keys", (TokenSigner signer) => Results.Json(signer.KeySet()));
        app.MapGet(tenantPath + "/oauth2/v2.0/authorize", PickUser);
        app.MapPost(tenantPath + "/oauth2/v2.0/authorize", IssueCodeAsync);
        app.MapPost(tenantPath + "/oauth2/v2.0/token", RedeemCodeAsync);
        app.MapGet(tenantPath + "/oauth2/v2.0/logout", SignOut);
    }

    private static IResult Discovery(HttpRequest request, LocalOidcSettings settings)
    {
        var tenantRoot = TenantRoot(request, settings);
        return Results.Json(new JsonObject
        {
            ["issuer"] = Issuer(request, settings),
            ["authorization_endpoint"] = tenantRoot + "/oauth2/v2.0/authorize",
            ["token_endpoint"] = tenantRoot + "/oauth2/v2.0/token",
            ["end_session_endpoint"] = tenantRoot + "/oauth2/v2.0/logout",
            ["jwks_uri"] = tenantRoot + "/discovery/v2.0/keys",
            ["response_types_supported"] = new JsonArray("code"),
            ["response_modes_supported"] = new JsonArray("query", "form_post"),
            ["subject_types_supported"] = new JsonArray("pairwise"),
            ["id_token_signing_alg_values_supported"] = new JsonArray("RS256"),
            ["scopes_supported"] = new JsonArray("openid", "profile", "email", "offline_access"),
            ["token_endpoint_auth_methods_supported"] = new JsonArray("client_secret_post", "private_key_jwt"),
            ["code_challenge_methods_supported"] = new JsonArray("S256"),
            ["claims_supported"] = new JsonArray("iss", "aud", "sub", "oid", "tid", "name", "preferred_username", "roles", "nonce", "iat", "nbf", "exp", "auth_time", "amr", "ver"),
        });
    }

    private static IResult PickUser(HttpRequest request, LocalOidcSettings settings)
    {
        if (!AuthorizationRequest.TryRead(name => QueryValue(request, name), settings, out _, out var error))
        {
            return Results.BadRequest(error);
        }

        var html = new StringBuilder()
            .Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Local sign-in</title></head><body>")
            .Append("<h1>Local OpenID Connect provider</h1><p>Development only. Sign in as:</p>")
            .Append("<form method=\"post\" action=\"").Append(Encode(request.Path.Value)).Append("\">");
        foreach (var name in AuthorizationRequest.ParameterNames)
        {
            if (QueryValue(request, name) is { } value)
            {
                AppendHidden(html, name, value);
            }
        }

        html.Append("<p><label><input type=\"checkbox\" name=\"").Append(SecondFactorField).Append("\" value=\"").Append(SkipSecondFactor).Append("\"> ")
            .Append("Sign in without a second factor (the token's amr has no mfa)</label></p>");
        foreach (var user in TestUsers.All)
        {
            var roles = user.Roles.Count == 0 ? "no app role" : string.Join(", ", user.Roles);
            html.Append("<p><button type=\"submit\" name=\"user\" value=\"").Append(Encode(user.Key)).Append("\">")
                .Append(Encode($"{user.Name} ({roles})")).Append("</button></p>");
        }

        html.Append("</form></body></html>");
        return Results.Content(html.ToString(), "text/html; charset=utf-8");
    }

    private static async Task<IResult> IssueCodeAsync(HttpRequest request, LocalOidcSettings settings, AuthorizationCodes codes)
    {
        var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
        if (!AuthorizationRequest.TryRead(name => FormValue(form, name), settings, out var authorization, out var error))
        {
            return Results.BadRequest(error);
        }

        if (TestUsers.Find(FormValue(form, "user")) is not { } user)
        {
            return Results.BadRequest("user must be one of the listed test users.");
        }

        var code = codes.Issue(user, authorization, secondFactor: FormValue(form, SecondFactorField) != SkipSecondFactor);
        var response = new Dictionary<string, string?> { ["code"] = code };
        if (authorization.State is not null)
        {
            response["state"] = authorization.State;
        }

        if (authorization.ResponseMode == "query")
        {
            return Results.Redirect(QueryHelpers.AddQueryString(authorization.RedirectUri.AbsoluteUri, response));
        }

        var html = new StringBuilder()
            .Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Signing in</title></head>")
            .Append("<body onload=\"document.forms[0].submit()\"><form method=\"post\" action=\"")
            .Append(Encode(authorization.RedirectUri.AbsoluteUri)).Append("\">");
        foreach (var (name, value) in response)
        {
            AppendHidden(html, name, value ?? string.Empty);
        }

        html.Append("<noscript><button type=\"submit\">Continue</button></noscript></form></body></html>");
        return Results.Content(html.ToString(), "text/html; charset=utf-8");
    }

    private static async Task<IResult> RedeemCodeAsync(
        HttpRequest request,
        LocalOidcSettings settings,
        AuthorizationCodes codes,
        TokenSigner signer,
        TimeProvider time)
    {
        var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
        if (FormValue(form, "grant_type") != "authorization_code")
        {
            return TokenError("unsupported_grant_type", "Only the authorization code grant is supported.");
        }

        // Any client secret or assertion is accepted: the provider only stands in for Entra on a developer's machine.
        if (!string.Equals(FormValue(form, "client_id"), settings.ClientId, StringComparison.OrdinalIgnoreCase)
            || (string.IsNullOrEmpty(FormValue(form, "client_secret")) && string.IsNullOrEmpty(FormValue(form, "client_assertion"))))
        {
            return TokenError("invalid_client", "client_id must be LocalOidc:ClientId, with a client_secret or client_assertion.", StatusCodes.Status401Unauthorized);
        }

        if (codes.Redeem(FormValue(form, "code")) is not { } issued)
        {
            return TokenError("invalid_grant", "The code is unknown, expired or already redeemed.");
        }

        if (FormValue(form, "redirect_uri") != issued.Request.RedirectUri.AbsoluteUri)
        {
            return TokenError("invalid_grant", "redirect_uri does not match the authorization request.");
        }

        if (issued.Request.CodeChallenge is { } challenge
            && (FormValue(form, "code_verifier") is not { } verifier
                || Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) != challenge))
        {
            return TokenError("invalid_grant", "code_verifier does not match the code_challenge.");
        }

        var now = time.GetUtcNow();
        var idToken = new JsonObject
        {
            ["ver"] = "2.0",
            ["iss"] = Issuer(request, settings),
            ["aud"] = settings.ClientId,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["nbf"] = now.ToUnixTimeSeconds(),
            ["exp"] = (now + TokenLifetime).ToUnixTimeSeconds(),
            ["auth_time"] = issued.AuthenticatedAt.ToUnixTimeSeconds(),
            ["tid"] = settings.TenantId,
            ["oid"] = issued.User.ObjectId,
            ["sub"] = "local-oidc-" + issued.User.Key,
            ["name"] = issued.User.Name,
            ["preferred_username"] = issued.User.UserName,
            ["amr"] = issued.SecondFactor ? new JsonArray("pwd", "mfa") : new JsonArray("pwd"),
        };
        if (issued.Request.Nonce is not null)
        {
            idToken["nonce"] = issued.Request.Nonce;
        }

        if (settings.OmitAuthTime)
        {
            idToken.Remove("auth_time");
        }

        // Entra leaves the claim out when the user holds no app role.
        if (issued.User.Roles.Count > 0)
        {
            idToken["roles"] = new JsonArray([.. issued.User.Roles.Select(role => JsonValue.Create(role))]);
        }

        request.HttpContext.Response.Headers.CacheControl = "no-store";
        return Results.Json(new JsonObject
        {
            ["token_type"] = "Bearer",
            ["scope"] = issued.Request.Scope ?? "openid profile",
            ["expires_in"] = (int)TokenLifetime.TotalSeconds,
            ["ext_expires_in"] = (int)TokenLifetime.TotalSeconds,
            ["access_token"] = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
            ["id_token"] = signer.Sign(idToken),
        });
    }

    private static IResult SignOut(HttpRequest request)
    {
        if (Uri.TryCreate(QueryValue(request, "post_logout_redirect_uri"), UriKind.Absolute, out var redirect)
            && (redirect.Scheme == Uri.UriSchemeHttps || redirect.Scheme == Uri.UriSchemeHttp)
            && AuthorizationRequest.IsLoopback(redirect))
        {
            return QueryValue(request, "state") is { } state
                ? Results.Redirect(QueryHelpers.AddQueryString(redirect.AbsoluteUri, "state", state))
                : Results.Redirect(redirect.AbsoluteUri);
        }

        return Results.Content("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Signed out</title></head><body><p>Signed out of the local provider.</p></body></html>", "text/html; charset=utf-8");
    }

    private static string Issuer(HttpRequest request, LocalOidcSettings settings) => TenantRoot(request, settings) + "/v2.0";

    private static string TenantRoot(HttpRequest request, LocalOidcSettings settings) =>
        $"{request.Scheme}://{request.Host}/{settings.TenantId}";

    private static string? QueryValue(HttpRequest request, string name) =>
        request.Query.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;

    private static string? FormValue(IFormCollection form, string name) =>
        form.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;

    private static void AppendHidden(StringBuilder html, string name, string value) =>
        html.Append("<input type=\"hidden\" name=\"").Append(Encode(name)).Append("\" value=\"").Append(Encode(value)).Append("\">");

    private static string Encode(string? value) => HtmlEncoder.Default.Encode(value ?? string.Empty);

    private static IResult TokenError(string error, string description, int statusCode = StatusCodes.Status400BadRequest) =>
        Results.Json(new JsonObject { ["error"] = error, ["error_description"] = description }, statusCode: statusCode);
}
