using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Users;

internal sealed class UserRepository(PlatformDbContext db) : IUserRepository
{
    public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<User>()
            .Where(u => u.ObjectId == objectId)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<User>()
            .Where(u => u.Id == userId)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken) =>
        db.Set<User>().AsTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

    public void Add(User user) => db.Set<User>().Add(user);

    public async Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        return await db.Set<User>()
            .Where(u => (u.RolesAtLastSignIn & roles) != UserRoles.None)
            .OrderBy(u => u.Id)
            .Take(maxCount)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
