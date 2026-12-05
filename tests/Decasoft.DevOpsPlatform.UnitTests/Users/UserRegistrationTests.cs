using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Users;

[TestClass]
public sealed class UserRegistrationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid ObjectId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [TestMethod]
    public async Task AFirstSignInAddsTheUserAndReturnsItsNewId()
    {
        var store = new FakeUserStore();

        var userId = await Registration(store).RegisterAsync(ObjectId, CancellationToken.None);

        var user = Assert.ContainsSingle(store.Saved);
        Assert.AreEqual(user.Id, userId);
        Assert.AreEqual(ObjectId, user.ObjectId);
        Assert.AreEqual(Now, user.RegisteredAtUtc);
    }

    [TestMethod]
    public async Task AKnownObjectIdReturnsItsIdWithoutAddingARow()
    {
        var store = new FakeUserStore();
        var first = await Registration(store).RegisterAsync(ObjectId, CancellationToken.None);

        var second = await Registration(store).RegisterAsync(ObjectId, CancellationToken.None);

        Assert.AreEqual(first, second);
        Assert.ContainsSingle(store.Saved);
        Assert.AreEqual(1, store.SaveCalls);
    }

    [TestMethod]
    public async Task ADuplicateKeyOnSaveReturnsTheIdTheOtherSignInStored()
    {
        // The other sign-in commits between this one's lookup and its save.
        var store = new FakeUserStore { CommitBeforeNextSave = (ObjectId, 42) };

        var userId = await Registration(store).RegisterAsync(ObjectId, CancellationToken.None);

        Assert.AreEqual(42, userId);
        Assert.IsEmpty(store.Saved);
    }

    [TestMethod]
    public async Task AnEmptyObjectIdIsRefused()
    {
        var store = new FakeUserStore();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Registration(store).RegisterAsync(Guid.Empty, CancellationToken.None));

        Assert.AreEqual("user.object_id_invalid", error.Code);
        Assert.AreEqual(DomainErrorKind.Validation, error.Kind);
        Assert.AreEqual(0, store.SaveCalls);
    }

    private static UserRegistration Registration(FakeUserStore store) => new(store, store, new FixedTime(Now));

    /// <summary>Honours the real contract: a pending row gets its key on save, and a second row with the same object ID is a duplicate key.</summary>
    private sealed class FakeUserStore : IUserRepository, IUnitOfWork
    {
        private readonly Dictionary<Guid, int> _committed = [];
        private readonly List<User> _pending = [];

        public List<User> Saved { get; } = [];

        public int SaveCalls { get; private set; }

        public (Guid ObjectId, int UserId)? CommitBeforeNextSave { get; set; }

        public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken)
        {
            // The service's selector is u => (int?)u.Id: answer it from the committed keys.
            object? id = _committed.TryGetValue(objectId, out var userId) ? userId : null;
            return Task.FromResult((TResult?)id);
        }

        public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Registration looks users up by object ID only.");

        public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Registration changes no existing user.");

        public void Add(User user) => _pending.Add(user);

        public Task SaveAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            if (CommitBeforeNextSave is { } other)
            {
                _committed[other.ObjectId] = other.UserId;
                CommitBeforeNextSave = null;
            }

            if (_pending.Any(user => _committed.ContainsKey(user.ObjectId)))
            {
                _pending.Clear();
                throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
            }

            foreach (var user in _pending)
            {
                typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, 100 + Saved.Count);
                _committed[user.ObjectId] = user.Id;
                Saved.Add(user);
            }

            _pending.Clear();
            return Task.CompletedTask;
        }

        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Registration saves once; it never needs a transaction.");
    }
}
