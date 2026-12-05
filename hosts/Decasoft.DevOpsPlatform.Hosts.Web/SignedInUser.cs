using System.Globalization;
using System.Security.Claims;
using Decasoft.DevOpsPlatform.Domain.Abstractions;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static class PlatformClaims
{
    // Entra's names, kept as issued: MapInboundClaims is off (Program.cs).
    public const string ObjectId = "oid";
    public const string Roles = "roles";

    // Added to the session cookie at sign-in, never taken from the token.
    public const string UserId = "platform_user_id";
    public const string SessionExpires = "platform_session_expires";
}

internal sealed class SignedInUser : ICurrentUser
{
    private SignedInUser(int userId, Guid objectId, IReadOnlyList<string> roles)
    {
        UserId = userId;
        ObjectId = objectId;
        Roles = roles;
    }

    public int UserId { get; }

    public Guid ObjectId { get; }

    public IReadOnlyList<string> Roles { get; }

    /// <returns>Null when the principal is not a platform session that is still open at <paramref name="utcNow"/>.</returns>
    public static SignedInUser? FromPrincipal(ClaimsPrincipal principal, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(principal);

        if (principal.Identity?.IsAuthenticated != true
            || !int.TryParse(principal.FindFirst(PlatformClaims.UserId)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var userId)
            || userId <= 0
            || !Guid.TryParse(principal.FindFirst(PlatformClaims.ObjectId)?.Value, out var objectId)
            || objectId == Guid.Empty
            || !long.TryParse(principal.FindFirst(PlatformClaims.SessionExpires)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var expiresAt)
            || utcNow.ToUnixTimeSeconds() >= expiresAt)
        {
            return null;
        }

        return new SignedInUser(userId, objectId, [.. principal.FindAll(PlatformClaims.Roles).Select(claim => claim.Value)]);
    }
}
