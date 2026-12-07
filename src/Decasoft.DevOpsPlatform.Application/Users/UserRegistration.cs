using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Users;

/// <summary>
/// Adds the platform user on first sign-in and keeps the roles of the latest one. Runs inside the sign-in request, where there
/// is no current user yet: nothing here may read <see cref="ICurrentUser"/>.
/// </summary>
public sealed class UserRegistration(IUserRepository users, IUnitOfWork unitOfWork, TimeProvider time)
{
    private const int RoleWriteAttempts = 3;

    /// <param name="roles">The roles of the token the sign-in validated.</param>
    /// <returns>The platform user id for <paramref name="objectId"/>, whether it was added now or before.</returns>
    public async Task<int> RegisterAsync(Guid objectId, IReadOnlyCollection<string> roles, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var signedInWith = SignInRoles.From(roles);
        if (await FindAsync(objectId, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            await RecordRolesAsync(existing, signedInWith, cancellationToken).ConfigureAwait(false);
            return existing.UserId;
        }

        var user = User.Register(objectId, signedInWith, time.GetUtcNow());
        users.Add(user);
        try
        {
            await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
            return user.Id;
        }
        catch (DomainException error) when (error.Code == PersistenceErrorCodes.DuplicateKey)
        {
            // A simultaneous sign-in, or a retried commit that had succeeded, stored the row first.
            var stored = await FindAsync(objectId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The user row was reported as a duplicate but can't be found.", error);
            await RecordRolesAsync(stored, signedInWith, cancellationToken).ConfigureAwait(false);
            return stored.UserId;
        }
    }

    /// <summary>A sign-in whose token carries no app role: a known user's stored roles are cleared, and no user is added.</summary>
    public async Task RecordSignInWithoutAppRoleAsync(Guid objectId, CancellationToken cancellationToken)
    {
        if (await FindAsync(objectId, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            await RecordRolesAsync(existing, UserRoles.None, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RecordRolesAsync(StoredUser stored, UserRoles roles, CancellationToken cancellationToken)
    {
        if (stored.Roles == roles)
        {
            return;
        }

        for (var attempt = 1; ; attempt++)
        {
            var user = await users.GetForUpdateAsync(stored.UserId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The user row was found but can't be loaded.");
            if (!user.RecordSignInRoles(roles))
            {
                return;
            }

            try
            {
                await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (DomainException error) when (error.Code == PersistenceErrorCodes.ConcurrencyConflict && attempt < RoleWriteAttempts)
            {
                // A sign-out or another sign-in saved the row meanwhile, or this save ran again after its commit's answer was lost:
                // the unit of work dropped the row, so it is read again, and roles already stored end the loop.
            }
        }
    }

    private Task<StoredUser?> FindAsync(Guid objectId, CancellationToken cancellationToken) =>
        users.FindByObjectIdAsync(objectId, u => new StoredUser(u.Id, u.RolesAtLastSignIn), cancellationToken);

    private sealed record StoredUser(int UserId, UserRoles Roles);
}
