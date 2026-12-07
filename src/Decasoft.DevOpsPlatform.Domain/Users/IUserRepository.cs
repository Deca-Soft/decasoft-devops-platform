using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Users;

public interface IUserRepository
{
    Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken);

    Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken);

    Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken);

    void Add(User user);

    /// <summary>The users whose latest sign-in carried any of <paramref name="roles"/>, lowest id first; at most <paramref name="maxCount"/>.</summary>
    Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken);
}
