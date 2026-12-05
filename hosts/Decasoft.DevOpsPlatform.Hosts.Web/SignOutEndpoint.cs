using Decasoft.DevOpsPlatform.Application.Users;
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
    private static async Task<IResult> SignOutAsync(HttpContext context, IAntiforgery antiforgery, UserSessions sessions, TimeProvider time)
    {
        if (!await antiforgery.IsRequestValidAsync(context))
        {
            return TypedResults.BadRequest();
        }

        // Clearing this browser's cookie leaves the user's other cookies and open circuits valid: end them all on the server.
        if (SignedInUser.FromPrincipal(context.User, time.GetUtcNow()) is { } user)
        {
            await sessions.RevokeAllAsync(user.UserId, context.RequestAborted);
        }

        return TypedResults.SignOut(
            new AuthenticationProperties { RedirectUri = SignedOutPath },
            [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
    }
}
