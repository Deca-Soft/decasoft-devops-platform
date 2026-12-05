using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Users;

/// <summary>
/// Adds the platform user on first sign-in. Runs inside the sign-in request, where there is no current user yet:
/// nothing here may read <see cref="ICurrentUser"/>.
/// </summary>
public sealed class UserRegistration(IUserRepository users, IUnitOfWork unitOfWork, TimeProvider time)
{
    /// <returns>The platform user id for <paramref name="objectId"/>, whether it was added now or before.</returns>
    public async Task<int> RegisterAsync(Guid objectId, CancellationToken cancellationToken)
    {
        if (await FindAsync(objectId, cancellationToken).ConfigureAwait(false) is { } existingUserId)
        {
            return existingUserId;
        }

        var user = User.Register(objectId, time.GetUtcNow());
        users.Add(user);
        try
        {
            await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
            return user.Id;
        }
        catch (DomainException error) when (error.Code == PersistenceErrorCodes.DuplicateKey)
        {
            // A simultaneous sign-in, or a retried commit that had succeeded, stored the row first.
            return await FindAsync(objectId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The user row was reported as a duplicate but can't be found.", error);
        }
    }

    private Task<int?> FindAsync(Guid objectId, CancellationToken cancellationToken) =>
        users.FindByObjectIdAsync(objectId, u => (int?)u.Id, cancellationToken);
}
