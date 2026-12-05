using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Users;

/// <summary>
/// Server-side end of a user's sessions: a cookie stays readable until it expires, so signing out records a stamp
/// that every session begun before it fails against. Runs where there is no current user: nothing here reads it.
/// </summary>
public sealed class UserSessions(IUserRepository users, IUnitOfWork unitOfWork, TimeProvider time)
{
    public async Task<bool> IsOpenAsync(int userId, DateTimeOffset sessionIssuedAtUtc, CancellationToken cancellationToken)
    {
        var stamp = await users.FindByIdAsync(userId, u => new SessionStamp(u.SessionsRevokedAtUtc), cancellationToken).ConfigureAwait(false);
        return stamp is not null && (stamp.RevokedAtUtc is not { } revokedAtUtc || sessionIssuedAtUtc > revokedAtUtc);
    }

    public async Task RevokeAllAsync(int userId, CancellationToken cancellationToken)
    {
        try
        {
            await RevokeOnceAsync(userId, cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code == PersistenceErrorCodes.ConcurrencyConflict)
        {
            // Another sign-out of this user saved first, possibly with an earlier stamp: read it again and add ours.
            await RevokeOnceAsync(userId, cancellationToken).ConfigureAwait(false);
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
