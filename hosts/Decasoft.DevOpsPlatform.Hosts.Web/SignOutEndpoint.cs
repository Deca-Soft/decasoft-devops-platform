using Decasoft.DevOpsPlatform.Application.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static partial class SignOutEndpoint
{
    public const string Path = "/authentication/sign-out";
    public const string SignedOutPath = "/signed-out";

    // Any signed-in user, not the app-role fallback policy: an account without a role must still be able to sign out. A
    // browser whose cookie the session check rejected gets through too, so it reaches the Entra sign-out, not the sign-in.
    public static IEndpointConventionBuilder MapSignOut(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost(Path, SignOutAsync)
            .RequireAuthorization(policy => policy.RequireAssertion(context =>
                context.User.Identity?.IsAuthenticated == true
                || (context.Resource is HttpContext http && HasSessionCookie(http))));

    private static async Task<IResult> SignOutAsync(HttpContext context, IAntiforgery antiforgery, UserSessions sessions, TimeProvider time, ILoggerFactory loggers)
    {
        // An ended or unreadable session has nothing to revoke. Its form token was bound to the user the cookie no longer
        // authenticates, so it can't pass the antiforgery check; all that is left is clearing the cookie and Entra's sign-out.
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return EndSession();
        }

        // Checked here: the antiforgery middleware validates only endpoints that bind a form, and this one binds none.
        if (!await antiforgery.IsRequestValidAsync(context))
        {
            return TypedResults.BadRequest();
        }

        // Clearing this browser's cookie leaves the user's other cookies and open circuits valid: end them all on the server.
        if (SignedInUser.FromPrincipal(context.User, time.GetUtcNow()) is { } user)
        {
            try
            {
                await sessions.RevokeAllAsync(user.UserId, SessionEndReason.SignedOut, context.RequestAborted);
            }
            catch (Exception error) when (!context.RequestAborted.IsCancellationRequested)
            {
                // The top of this request: a failed revoke must still end this browser's session and the Entra one.
                LogRevokeFailed(loggers.CreateLogger(typeof(SignOutEndpoint)), error.GetType().Name);
            }
        }

        return EndSession();
    }

    private static SignOutHttpResult EndSession() => TypedResults.SignOut(
        new AuthenticationProperties { RedirectUri = SignedOutPath },
        [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);

    private static bool HasSessionCookie(HttpContext context) =>
        context.RequestServices.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme).Cookie.Name is { } name
        && context.Request.Cookies.ContainsKey(name);

    [LoggerMessage(Level = LogLevel.Error, Message = "Signing out could not end the user's other sessions ({ErrorType}); this browser was signed out.")]
    private static partial void LogRevokeFailed(ILogger logger, string errorType);
}
