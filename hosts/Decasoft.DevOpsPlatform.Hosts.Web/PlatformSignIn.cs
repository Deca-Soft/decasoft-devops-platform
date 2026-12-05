using System.Globalization;
using System.Security.Claims;
using Decasoft.DevOpsPlatform.Application.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// The options and their events are shared by every request, so the Scoped services come from the request's own scope.
// Nothing on these paths reads ICurrentUser (a request scope has none).
internal static class PlatformSignIn
{
    /// <summary>Wraps whatever handler Microsoft.Identity.Web set, and runs only when that one accepted the token.</summary>
    public static void AddPlatformSessionOnTokenValidated(OpenIdConnectOptions options, SignInSessionOptions session, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);

        var previous = options.Events.OnTokenValidated;
        options.Events.OnTokenValidated = async context =>
        {
            await previous(context).ConfigureAwait(false);
            if (context.Result is null)
            {
                await AddPlatformSessionAsync(context, session, time).ConfigureAwait(false);
            }
        };
    }

    /// <summary>
    /// Every request with the cookie to an endpoint that needs a session is checked like an operation, so a session that
    /// expired, was signed out, or comes from before platform users is challenged again instead of opening a circuit that
    /// can run nothing.
    /// </summary>
    public static void RejectEndedSessionsOnValidatePrincipal(CookieAuthenticationOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);

        var previous = options.Events.OnValidatePrincipal;
        options.Events.OnValidatePrincipal = async context =>
        {
            await previous(context).ConfigureAwait(false);
            if (context.Principal is { } principal && !await IsOpenAsync(context.HttpContext, principal, time).ConfigureAwait(false))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme).ConfigureAwait(false);
            }
        };
    }

    private static async Task<bool> IsOpenAsync(HttpContext httpContext, ClaimsPrincipal principal, TimeProvider time)
    {
        var now = time.GetUtcNow();
        if (!PlatformClaims.HasAppRole(principal))
        {
            // Can reach nothing but access-denied and sign-out: no platform user, only the expiry to check.
            return PlatformSession.Read(principal, now) is not null;
        }

        // Anonymous endpoints show nothing a session protects, so they skip the read; a request with no endpoint keeps it
        // (docs/17 "Stale user in a circuit").
        return SignedInUser.FromPrincipal(principal, now) is { } user
            && (httpContext.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null
                || await httpContext.RequestServices.GetRequiredService<UserSessions>()
                    .IsOpenAsync(user.UserId, user.SessionIssuedAtUtc, httpContext.RequestAborted).ConfigureAwait(false));
    }

    private static async Task AddPlatformSessionAsync(TokenValidatedContext context, SignInSessionOptions session, TimeProvider time)
    {
        // The same Single rule the session applies: registering under one of two object IDs would add a row no session can use.
        if (context.Principal?.Identity is not ClaimsIdentity identity
            || !Guid.TryParse(PlatformClaims.Single(context.Principal, PlatformClaims.ObjectId), out var objectId)
            || objectId == Guid.Empty)
        {
            context.Fail("The token has no single object ID.");
            return;
        }

        // A claims-mapping policy can put any claim in a token, and claim lookups ignore case.
        if (identity.Claims.Any(claim => PlatformClaims.SessionTypes.Contains(claim.Type, StringComparer.OrdinalIgnoreCase)))
        {
            context.Fail("The token carries a claim reserved for the platform session.");
            return;
        }

        // A tenant account without an app role can only see access-denied and sign out: it gets no platform user.
        if (PlatformClaims.HasAppRole(context.Principal))
        {
            var registration = context.HttpContext.RequestServices.GetRequiredService<UserRegistration>();
            var userId = await registration.RegisterAsync(objectId, context.HttpContext.RequestAborted).ConfigureAwait(false);
            identity.AddClaim(new Claim(PlatformClaims.UserId, userId.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer32));
        }

        // The user ID comes from the database; the session times from TimeProvider and Session:Lifetime.
        var now = time.GetUtcNow();
        var expires = now + session.Lifetime;
        identity.AddClaim(new Claim(PlatformClaims.SessionIssued, PlatformSession.FormatIssued(now), ClaimValueTypes.Double));
        identity.AddClaim(new Claim(PlatformClaims.SessionExpires, expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));

        // The cookie ends when the claim does; AllowRefresh off so the cookie handler never slides it past.
        var properties = context.Properties ?? throw new InvalidOperationException("The sign-in has no authentication properties.");
        properties.IssuedUtc = now;
        properties.ExpiresUtc = expires;
        properties.AllowRefresh = false;
    }
}
