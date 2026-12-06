using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Users;

/// <summary>
/// Server-side end of a user's sessions: a cookie stays readable until it expires, so signing out records a stamp
/// that every session begun at or before it fails against. Runs where there is no current user: nothing here reads it.
/// </summary>
public sealed class UserSessions(IUserRepository users, IUnitOfWork unitOfWork, TimeProvider time)
{
    // Each conflict means another sign-out of the same user committed; five covers five tabs signing out at once.
    private const int MaxRevokeAttempts = 5;

    public async Task<bool> IsOpenAsync(int userId, DateTimeOffset sessionIssuedAtUtc, CancellationToken cancellationToken)
    {
        var stamp = await users.FindByIdAsync(userId, u => new SessionStamp(u.SessionsRevokedAtUtc), cancellationToken).ConfigureAwait(false);
        return stamp is not null && (stamp.RevokedAtUtc is not { } revokedAtUtc || sessionIssuedAtUtc > revokedAtUtc);
    }

    public async Task RevokeAllAsync(int userId, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await RevokeOnceAsync(userId, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (DomainException error) when (error.Code == PersistenceErrorCodes.ConcurrencyConflict && attempt < MaxRevokeAttempts)
            {
                // Another sign-out of this user saved first, possibly with an earlier stamp: read it again and add ours.
            }
        }
    }

    private async Task RevokeOnceAsync(int userId, CancellationToken cancellationToken)
    {
        var user = await users.GetForUpdateAsync(userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return;
        }

        user.RevokeSessions(time.GetUtcNow());
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
    }
}

public sealed record SessionStamp(DateTimeOffset? RevokedAtUtc);
