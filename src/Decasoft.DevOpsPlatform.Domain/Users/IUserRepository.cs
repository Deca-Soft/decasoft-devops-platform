using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Users;

public interface IUserRepository
{
    Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken);

    void Add(User user);
}
