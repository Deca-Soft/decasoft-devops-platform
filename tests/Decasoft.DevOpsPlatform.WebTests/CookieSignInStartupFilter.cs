using System.Globalization;
using System.Security.Claims;
using Decasoft.DevOpsPlatform.Application.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.WebTests;

// Issues the real session cookie, as /signin-oidc does after Entra, so sign-out can be tested end to end.
internal sealed class CookieSignInStartupFilter : IStartupFilter
{
    public const string Path = "/test-only/cookie-sign-in";
    public const string UserName = "Cookie User";

    // The cookie every build before platform users issued: Entra's claims only.
    public const string EntraOnlyPath = "/test-only/entra-only-cookie-sign-in";

    private const string ObjectId = "00000000-0000-0000-0000-000000000002";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Map(Path, branch => branch.Run(async context =>
        {
            var userId = await context.RequestServices.GetRequiredService<UserRegistration>().RegisterAsync(Guid.Parse(ObjectId), [], context.RequestAborted);
            var now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
            await SignInAsync(context,
            [
                new Claim("platform_user_id", userId.ToString(CultureInfo.InvariantCulture)),
                new Claim("platform_session_issued", now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
                new Claim("platform_session_expires", now.AddHours(1).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            ]);
        }));
        app.Map(EntraOnlyPath, branch => branch.Run(context => SignInAsync(context, [])));
        next(app);
    };

    private static Task SignInAsync(HttpContext context, IEnumerable<Claim> platformClaims)
    {
        // Map moves the path into PathBase, which would scope the cookie to this path only.
        context.Request.PathBase = PathString.Empty;
        var identity = new ClaimsIdentity(
            [new Claim("name", UserName), new Claim("oid", ObjectId), new Claim("roles", "Requester"), .. platformClaims],
            CookieAuthenticationDefaults.AuthenticationScheme,
            nameType: "name",
            roleType: "roles");
        // The OpenID Connect handler accepts only a cookie that it issued itself, marked by this item.
        var properties = new AuthenticationProperties();
        properties.Items[".AuthScheme"] = OpenIdConnectDefaults.AuthenticationScheme;
        return context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), properties);
    }
}
