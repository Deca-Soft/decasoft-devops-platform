using System.Globalization;
using System.Security.Claims;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static class PlatformClaims
{
    // Entra's names, kept as issued: MapInboundClaims is off (Program.cs).
    public const string ObjectId = "oid";
    public const string Roles = "roles";

    // Added to the session cookie at sign-in; a token carrying any of them, in any casing, is refused.
    public const string UserId = "platform_user_id";
    public const string SessionIssued = "platform_session_issued";
    public const string SessionExpires = "platform_session_expires";

    public static IReadOnlyList<string> SessionTypes { get; } = [UserId, SessionIssued, SessionExpires];

    public static bool HasAppRole(ClaimsPrincipal principal) =>
        principal.FindAll(Roles).Any(role => AppRoles.All.Contains(role.Value));

    // Ignoring case on purpose: the cookie's ClaimsIdentity matches types that way, but the token's CaseSensitiveClaimsIdentity
    // does not, so FindAll would count differently at sign-in. Anything but exactly one claim makes the value ambiguous.
    public static string? Single(ClaimsPrincipal principal, string type)
    {
        var claims = principal.Claims.Where(claim => string.Equals(claim.Type, type, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return claims.Count == 1 ? claims[0].Value : null;
    }
}

/// <summary>The session facts the sign-in added. A roleless account's session has no platform user.</summary>
internal sealed record PlatformSession(int? UserId, DateTimeOffset IssuedAtUtc)
{
    private static readonly decimal MaxIssuedMilliseconds =
        (DateTimeOffset.MaxValue.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / TimeSpan.TicksPerMillisecond;

    // Milliseconds since the Unix epoch down to the tick, as precise as Users.SessionsRevokedAtUtc: a sign-in in the same
    // millisecond after a sign-out must still compare as later. Whole milliseconds, as older cookies carry, still parse.
    public static string FormatIssued(DateTimeOffset issuedAtUtc) =>
        ((decimal)(issuedAtUtc.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / TimeSpan.TicksPerMillisecond).ToString(CultureInfo.InvariantCulture);

    /// <returns>Null when the principal is not a session the sign-in issued, or it has expired at <paramref name="utcNow"/>.</returns>
    public static PlatformSession? Read(ClaimsPrincipal principal, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(principal);

        if (principal.Identity?.IsAuthenticated != true
            || ParseIssued(PlatformClaims.Single(principal, PlatformClaims.SessionIssued)) is not { } issuedAtUtc
            || !long.TryParse(PlatformClaims.Single(principal, PlatformClaims.SessionExpires), NumberStyles.None, CultureInfo.InvariantCulture, out var expiresAt)
            || utcNow.ToUnixTimeSeconds() >= expiresAt)
        {
            return null;
        }

        var userIds = principal.FindAll(PlatformClaims.UserId).Take(2).ToList();
        if (userIds.Count == 0)
        {
            return new PlatformSession(null, issuedAtUtc);
        }

        return userIds.Count == 1
            && int.TryParse(userIds[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var userId)
            && userId > 0
                ? new PlatformSession(userId, issuedAtUtc)
                : null;
    }

    private static DateTimeOffset? ParseIssued(string? value) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var milliseconds) && milliseconds <= MaxIssuedMilliseconds
            ? DateTimeOffset.UnixEpoch.AddTicks((long)(milliseconds * TimeSpan.TicksPerMillisecond))
            : null;
}

internal sealed class SignedInUser : ICurrentUser
{
    private SignedInUser(int userId, Guid objectId, IReadOnlyList<string> roles, DateTimeOffset sessionIssuedAtUtc)
    {
        UserId = userId;
        ObjectId = objectId;
        Roles = roles;
        SessionIssuedAtUtc = sessionIssuedAtUtc;
    }

    public int UserId { get; }

    public Guid ObjectId { get; }

    public IReadOnlyList<string> Roles { get; }

    public DateTimeOffset SessionIssuedAtUtc { get; }

    /// <returns>
    /// Null unless the principal is an unexpired session of a platform user. Sign-out is not checked here: that needs the
    /// database (UserSessions).
    /// </returns>
    public static SignedInUser? FromPrincipal(ClaimsPrincipal principal, DateTimeOffset utcNow)
    {
        if (PlatformSession.Read(principal, utcNow) is not { UserId: { } userId } session
            || !Guid.TryParse(PlatformClaims.Single(principal, PlatformClaims.ObjectId), out var objectId)
            || objectId == Guid.Empty)
        {
            return null;
        }

        return new SignedInUser(userId, objectId, [.. principal.FindAll(PlatformClaims.Roles).Select(claim => claim.Value)], session.IssuedAtUtc);
    }
}
