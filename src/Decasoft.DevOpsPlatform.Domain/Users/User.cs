using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Users;

/// <summary>
/// A person who has signed in at least once with an app role. Only the Entra object ID is kept, never names or e-mail.
/// Not an <see cref="AuditableEntity"/>: it is created during sign-in, before there is a user to stamp it with.
/// </summary>
public sealed class User
{
    private User()
    {
    }

    public int Id { get; private set; }

    /// <summary>The Microsoft Entra object ID (<c>oid</c> claim); unique.</summary>
    public Guid ObjectId { get; private set; }

    public DateTimeOffset RegisteredAtUtc { get; private set; }

    /// <summary>Every session this user began at or before this moment is over (set by signing out).</summary>
    public DateTimeOffset? SessionsRevokedAtUtc { get; private set; }

    public int Version { get; private set; }

    public static User Register(Guid objectId, DateTimeOffset registeredAtUtc)
    {
        if (objectId == Guid.Empty)
        {
            throw new DomainException("user.object_id_invalid", DomainErrorKind.Validation, "A platform user needs the Entra object ID of the signed-in account.");
        }

        return new User
        {
            ObjectId = objectId,
            RegisteredAtUtc = registeredAtUtc.ToUniversalTime(),
        };
    }

    /// <summary>Never moves the stamp back: an earlier stamp would reopen sessions a later sign-out ended.</summary>
    public void RevokeSessions(DateTimeOffset revokedAtUtc)
    {
        var stamp = revokedAtUtc.ToUniversalTime();
        if (SessionsRevokedAtUtc is not { } current || stamp > current)
        {
            SessionsRevokedAtUtc = stamp;
        }

        Version++;
    }
}
