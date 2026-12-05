using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Decasoft.DevOpsPlatform.WebTests;

// Issues the real session cookie, as /signin-oidc does after Entra, so sign-out can be tested end to end.
internal sealed class CookieSignInStartupFilter : IStartupFilter
{
    public const string Path = "/test-only/cookie-sign-in";
    public const string UserName = "Cookie User";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Map(Path, branch => branch.Run(context =>
        {
            // Map moves the path into PathBase, which would scope the cookie to this path only.
            context.Request.PathBase = PathString.Empty;
            var identity = new ClaimsIdentity(
                [new Claim("name", UserName), new Claim("oid", "00000000-0000-0000-0000-000000000002"), new Claim("roles", "Requester")],
                CookieAuthenticationDefaults.AuthenticationScheme,
                nameType: "name",
                roleType: "roles");
            // The OpenID Connect handler accepts only a cookie that it issued itself, marked by this item.
            var properties = new AuthenticationProperties();
            properties.Items[".AuthScheme"] = OpenIdConnectDefaults.AuthenticationScheme;
            return context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), properties);
        }));
        next(app);
    };
}
