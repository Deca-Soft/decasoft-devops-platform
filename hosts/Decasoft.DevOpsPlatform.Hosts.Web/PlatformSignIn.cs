using System.Globalization;
using System.Security.Claims;
using Decasoft.DevOpsPlatform.Application.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.StaticAssets;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// The options and their events are shared by every request, so the Scoped services come from the request's own scope.
// Nothing on these paths reads ICurrentUser (a request scope has none).
internal static partial class PlatformSignIn
{
    public const string SessionCookieName = "__Host-DevopsApp";

    private const string RefusalKey = "Decasoft.PlatformSignIn.Refusal";
    private const string SignInFailedPath = "/sign-in-failed";
    private const string UnrecognizedError = "unrecognized";

    // The error codes of RFC 6749 4.1.2.1 and 5.2 and OpenID Connect Core 3.1.2.6; anything else in the callback is the caller's text.
    private static readonly HashSet<string> ProtocolErrors = new(StringComparer.Ordinal)
    {
        "access_denied", "invalid_request", "unauthorized_client", "unsupported_response_type", "invalid_scope", "server_error",
        "temporarily_unavailable", "invalid_client", "invalid_grant", "unsupported_grant_type", "interaction_required",
        "login_required", "account_selection_required", "consent_required", "invalid_request_uri", "invalid_request_object",
        "request_not_supported", "request_uri_not_supported", "registration_not_supported",
    };

    private enum SignInFailure
    {
        Other,
        IdentityProviderError,
        ProtocolValidationFailed,
        TokenRejected,
        ClaimTypesDifferOnlyInCase,
        NoSingleObjectId,
        ReservedSessionClaim,
        IdTokenInAuthorizationResponse,
    }

    /// <summary>
    /// The handler writes the callback's error, description and URI into its own log line and exception message, which reach
    /// every provider under that provider's own rules; Entra's description can name the account, so only a known code stays.
    /// </summary>
    public static void HideEntraErrorTextOnMessageReceived(OpenIdConnectOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var previous = options.Events.OnMessageReceived;
        options.Events.OnMessageReceived = context =>
        {
            if (context.ProtocolMessage is { Error: { Length: > 0 } error } message)
            {
                message.Error = ProtocolErrors.Contains(error) ? error : UnrecognizedError;
                message.ErrorDescription = null;
                message.ErrorUri = null;
            }

            return previous(context);
        };
    }

    /// <summary>
    /// Logs before the handler set earlier runs, so one that takes over the failure still leaves the warning; if none does, the
    /// browser goes to the sign-in-failed page instead of an unhandled exception, whose log line would carry Entra's description.
    /// </summary>
    public static void HandleRemoteFailures(OpenIdConnectOptions options, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        var previous = options.Events.OnRemoteFailure;
        options.Events.OnRemoteFailure = async context =>
        {
            var failure = context.Failure;
            // The handler's own nonce, state and hash checks throw this type too; only Entra's answer carries an error code.
            var entraError = failure is OpenIdConnectProtocolException && failure.Data["error"] is string { Length: > 0 } error ? error : null;
            var reason = failure switch
            {
                { Data: var data } when data[RefusalKey] is SignInFailure refusal => refusal,
                OpenIdConnectProtocolException => entraError is null ? SignInFailure.ProtocolValidationFailed : SignInFailure.IdentityProviderError,
                SecurityTokenException => SignInFailure.TokenRejected,
                _ => SignInFailure.Other,
            };
            var protocolError = entraError is null ? "none" : ProtocolErrors.Contains(entraError) ? entraError : UnrecognizedError;
            // Without the exception: Entra's error description can name the account.
            LogSignInFailed(logger, reason, protocolError, failure?.GetType().Name ?? "none");

            await previous(context).ConfigureAwait(false);
            if (context.Result is null)
            {
                context.Response.Redirect(context.Request.PathBase + SignInFailedPath);
                context.HandleResponse();
            }
        };
    }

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

    /// <summary>Wraps the token-validated handlers so the nonce check runs before any of them.</summary>
    public static void CheckNonceOnTokenValidated(OpenIdConnectOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.Events.OnTokenValidated = new RedeemedTokenNonceCheck(options.Events.OnTokenValidated).RunAsync;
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

        // Only anonymous static assets skip the read: every page renders the layout's signed-in user and sign-out form.
        return SignedInUser.FromPrincipal(principal, now) is { } user
            && (IsAnonymousStaticAsset(httpContext.GetEndpoint())
                || await httpContext.RequestServices.GetRequiredService<UserSessions>()
                    .IsOpenAsync(user.UserId, user.SessionIssuedAtUtc, httpContext.RequestAborted).ConfigureAwait(false));
    }

    private static bool IsAnonymousStaticAsset(Endpoint? endpoint) =>
        endpoint?.Metadata.GetMetadata<StaticAssetDescriptor>() is not null
            && endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;

    private static async Task AddPlatformSessionAsync(TokenValidatedContext context, SignInSessionOptions session, TimeProvider time)
    {
        // The token's identity matches claim types exactly and the cookie's ignores case, so such a token would carry one
        // set of roles or object IDs at sign-in and another in the session.
        if (context.Principal is { } token && PlatformClaims.HasTypesDifferingOnlyInCase(token))
        {
            context.Fail(Refusal(SignInFailure.ClaimTypesDifferOnlyInCase, "The token carries claim types that differ only in case."));
            return;
        }

        // The same Single rule the session applies: registering under one of two object IDs would add a row no session can use.
        if (context.Principal?.Identity is not ClaimsIdentity identity
            || !Guid.TryParse(PlatformClaims.Single(context.Principal, PlatformClaims.ObjectId), out var objectId)
            || objectId == Guid.Empty)
        {
            context.Fail(Refusal(SignInFailure.NoSingleObjectId, "The token has no single object ID."));
            return;
        }

        // A claims-mapping policy can put any claim in a token, and claim lookups ignore case.
        if (identity.Claims.Any(claim => PlatformClaims.SessionTypes.Contains(claim.Type, StringComparer.OrdinalIgnoreCase)))
        {
            context.Fail(Refusal(SignInFailure.ReservedSessionClaim, "The token carries a claim reserved for the platform session."));
            return;
        }

        // A tenant account without an app role can only see access-denied and sign out: it gets no platform user, and one it
        // already has keeps no roles, so it is no longer told a request needs a decision.
        var registration = context.HttpContext.RequestServices.GetRequiredService<UserRegistration>();
        if (PlatformClaims.HasAppRole(context.Principal))
        {
            IReadOnlyList<string> roles = [.. PlatformClaims.All(context.Principal, PlatformClaims.Roles).Select(claim => claim.Value)];
            var userId = await registration.RegisterAsync(objectId, roles, context.HttpContext.RequestAborted).ConfigureAwait(false);
            identity.AddClaim(new Claim(PlatformClaims.UserId, userId.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer32));
        }
        else
        {
            await registration.RecordSignInWithoutAppRoleAsync(objectId, context.HttpContext.RequestAborted).ConfigureAwait(false);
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

    // Once Microsoft.Identity.Web redeems the code (HandleCodeRedemption), the handler skips ValidateTokenResponse, its only
    // nonce check on the code flow, so the host runs it with what the handler would pass. A failure throws, as there.
    internal sealed class RedeemedTokenNonceCheck(Func<TokenValidatedContext, Task> next)
    {
        public Task RunAsync(TokenValidatedContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            // Null for an id_token posted in the authorization response, which the handler accepts whatever the response type
            // and checks only after these handlers ran; the host asks for the code alone, so nothing honest sends one.
            if (context.TokenEndpointResponse is not { } tokenResponse)
            {
                context.Fail(Refusal(SignInFailure.IdTokenInAuthorizationResponse, "The authorization response carried an id_token; the host asks for the code alone."));
                return Task.CompletedTask;
            }

            context.Options.ProtocolValidator.ValidateTokenResponse(new OpenIdConnectProtocolValidationContext
            {
                ClientId = context.Options.ClientId,
                ProtocolMessage = tokenResponse,
                ValidatedIdToken = context.SecurityToken,
                Nonce = context.Nonce,
            });

            return next(context);
        }
    }

    private static AuthenticationFailureException Refusal(SignInFailure reason, string message)
    {
        var failure = new AuthenticationFailureException(message);
        failure.Data[RefusalKey] = reason;
        return failure;
    }

    [LoggerMessage(EventId = 1, EventName = "SignInFailed", Level = LogLevel.Warning, Message = "Sign-in failed with {Reason} ({ErrorType}, protocol error {ProtocolError}); no session was issued.")]
    private static partial void LogSignInFailed(ILogger logger, SignInFailure reason, string protocolError, string errorType);
}
