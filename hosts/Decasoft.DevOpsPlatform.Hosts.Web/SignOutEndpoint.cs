using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static class SignOutEndpoint
{
    public const string Path = "/authentication/sign-out";
    public const string SignedOutPath = "/signed-out";

    // Any signed-in user, not the app-role fallback policy: an account without a role must still be able to sign out.
    public static IEndpointConventionBuilder MapSignOut(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost(Path, SignOutAsync)
            .RequireAuthorization(policy => policy.RequireAuthenticatedUser());

    // Checked here: the antiforgery middleware validates only endpoints that bind a form, and this one binds none.
    private static async Task<IResult> SignOutAsync(HttpContext context, IAntiforgery antiforgery)
    {
        if (!await antiforgery.IsRequestValidAsync(context))
        {
            return TypedResults.BadRequest();
        }

        return TypedResults.SignOut(
            new AuthenticationProperties { RedirectUri = SignedOutPath },
            [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
    }
}
