using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.WebTests;

// Hands out the key at Add, as IDENTITY would on save; the unit of work then has nothing tracked and opens no connection.
internal sealed class InMemoryUserRepository : IUserRepository
{
    private readonly Lock _gate = new();
    private readonly List<User> _users = [];
    private int _readsById;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _users.Count;
            }
        }
    }

    public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selector);
        lock (_gate)
        {
            var user = _users.FirstOrDefault(u => u.ObjectId == objectId);
            return Task.FromResult(user is null ? default : selector.Compile()(user));
        }
    }

    /// <summary>Every lookup by platform user id, which is what a session check costs.</summary>
    public int ReadsById
    {
        get
        {
            lock (_gate)
            {
                return _readsById;
            }
        }
    }

    public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selector);
        lock (_gate)
        {
            _readsById++;
            var user = _users.FirstOrDefault(u => u.Id == userId);
            return Task.FromResult(user is null ? default : selector.Compile()(user));
        }
    }

    // The stored instance itself: changes need no save, as tracked entities need one.
    public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_users.FirstOrDefault(u => u.Id == userId));
        }
    }

    public Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<int>>([.. _users.Where(u => (u.RolesAtLastSignIn & roles) != UserRoles.None).OrderBy(u => u.Id).Take(maxCount).Select(u => u.Id)]);
        }
    }

    public void Add(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_gate)
        {
            if (_users.Any(u => u.ObjectId == user.ObjectId))
            {
                throw new InvalidOperationException("The test store already has this object ID.");
            }

            typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, _users.Count + 1);
            _users.Add(user);
        }
    }
}
