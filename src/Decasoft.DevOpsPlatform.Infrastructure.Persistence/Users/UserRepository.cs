using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Users;

internal sealed class UserRepository(PlatformDbContext db) : IUserRepository
{
    public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity<TResult>();
        return db.Set<User>()
            .Where(u => u.ObjectId == objectId)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public void Add(User user) => db.Set<User>().Add(user);
}
