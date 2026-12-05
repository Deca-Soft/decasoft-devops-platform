using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Decasoft.DevOpsPlatform.WebTests;

// Returns the claims in the real session cookie, which is what a circuit opened by that browser starts with.
internal sealed class ClaimsEchoStartupFilter : IStartupFilter
{
    public const string Path = "/test-only/claims";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Map(Path, branch => branch.Run(async context =>
        {
            var result = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (!result.Succeeded)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            await context.Response.WriteAsJsonAsync(result.Principal.Claims.Select(claim => new SessionClaim(claim.Type, claim.Value)).ToArray());
        }));
        next(app);
    };
}

internal sealed record SessionClaim(string Type, string Value)
{
    public static ClaimsPrincipal ToPrincipal(IEnumerable<SessionClaim> claims) => new(new ClaimsIdentity(
        claims.Select(claim => new Claim(claim.Type, claim.Value)),
        CookieAuthenticationDefaults.AuthenticationScheme,
        nameType: "name",
        roleType: "roles"));
}
