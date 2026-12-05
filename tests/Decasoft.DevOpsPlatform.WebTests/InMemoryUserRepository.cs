using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.WebTests;

// Hands out the key at Add, as IDENTITY would on save; the unit of work then has nothing tracked and opens no connection.
internal sealed class InMemoryUserRepository : IUserRepository
{
    private readonly Lock _gate = new();
    private readonly List<User> _users = [];

    public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selector);
        lock (_gate)
        {
            var user = _users.FirstOrDefault(u => u.ObjectId == objectId);
            return Task.FromResult(user is null ? default : selector.Compile()(user));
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
