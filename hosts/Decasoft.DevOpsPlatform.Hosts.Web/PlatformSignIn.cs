using System.Globalization;
using System.Security.Claims;
using Decasoft.DevOpsPlatform.Application.Users;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static class PlatformSignIn
{
    /// <summary>Wraps whatever handler Microsoft.Identity.Web set, and runs only when that one accepted the token.</summary>
    public static void AddPlatformUserOnTokenValidated(OpenIdConnectOptions options, SignInSessionOptions session, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);

        var previous = options.Events.OnTokenValidated;
        options.Events.OnTokenValidated = async context =>
        {
            await previous(context).ConfigureAwait(false);
            if (context.Result is null)
            {
                await AddPlatformUserAsync(context, session, time).ConfigureAwait(false);
            }
        };
    }

    private static async Task AddPlatformUserAsync(TokenValidatedContext context, SignInSessionOptions session, TimeProvider time)
    {
        if (context.Principal?.Identity is not ClaimsIdentity identity
            || !Guid.TryParse(identity.FindFirst(PlatformClaims.ObjectId)?.Value, out var objectId)
            || objectId == Guid.Empty)
        {
            context.Fail("The token has no object ID.");
            return;
        }

        // The options and their events are shared by every request: the request's own scope is the only source of a
        // Scoped service here. Nothing on this path reads ICurrentUser (the request scope has none).
        var registration = context.HttpContext.RequestServices.GetRequiredService<UserRegistration>();
        var userId = await registration.RegisterAsync(objectId, context.HttpContext.RequestAborted).ConfigureAwait(false);

        // A claims-mapping policy can put any claim in a token: ours are dropped first, then set from the database.
        foreach (var claim in identity.FindAll(c => c.Type is PlatformClaims.UserId or PlatformClaims.SessionExpires).ToList())
        {
            identity.RemoveClaim(claim);
        }

        var now = time.GetUtcNow();
        var expires = now + session.Lifetime;
        identity.AddClaim(new Claim(PlatformClaims.UserId, userId.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer32));
        identity.AddClaim(new Claim(PlatformClaims.SessionExpires, expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));

        // The cookie ends when the claim does; AllowRefresh off so the cookie handler never slides it past.
        var properties = context.Properties ?? throw new InvalidOperationException("The sign-in has no authentication properties.");
        properties.IssuedUtc = now;
        properties.ExpiresUtc = expires;
        properties.AllowRefresh = false;
    }
}
