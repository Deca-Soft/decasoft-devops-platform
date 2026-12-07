using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.Extensions.Time.Testing;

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

        var userId = await Registration(store).RegisterAsync(ObjectId, [], CancellationToken.None);

        var user = Assert.ContainsSingle(store.Saved);
        Assert.AreEqual(user.Id, userId);
        Assert.AreEqual(ObjectId, user.ObjectId);
        Assert.AreEqual(Now, user.RegisteredAtUtc);
    }

    [TestMethod]
    public async Task AKnownObjectIdReturnsItsIdWithoutAddingARow()
    {
        var store = new FakeUserStore();
        var first = await Registration(store).RegisterAsync(ObjectId, [], CancellationToken.None);

        var second = await Registration(store).RegisterAsync(ObjectId, [], CancellationToken.None);

        Assert.AreEqual(first, second);
        Assert.ContainsSingle(store.Saved);
        Assert.AreEqual(1, store.SaveCalls);
    }

    [TestMethod]
    public async Task ADuplicateKeyOnSaveReturnsTheIdTheOtherSignInStored()
    {
        // The other sign-in commits between this one's lookup and its save.
        var store = new FakeUserStore { CommitBeforeNextSave = (ObjectId, 42) };

        var userId = await Registration(store).RegisterAsync(ObjectId, [], CancellationToken.None);

        Assert.AreEqual(42, userId);
        Assert.IsEmpty(store.Saved);
    }

    [TestMethod]
    public async Task AnEmptyObjectIdIsRefused()
    {
        var store = new FakeUserStore();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Registration(store).RegisterAsync(Guid.Empty, [], CancellationToken.None));

        Assert.AreEqual("user.object_id_invalid", error.Code);
        Assert.AreEqual(DomainErrorKind.Validation, error.Kind);
        Assert.AreEqual(0, store.SaveCalls);
    }

    [TestMethod]
    public async Task AFirstSignInKeepsTheTokensAppRolesAndDropsAnyOtherValue()
    {
        var store = new FakeUserStore();

        await Registration(store).RegisterAsync(ObjectId, [AppRoles.Approver, AppRoles.Requester, "approver", "Owner"], CancellationToken.None);

        Assert.AreEqual(UserRoles.Approver | UserRoles.Requester, Assert.ContainsSingle(store.Saved).RolesAtLastSignIn);
    }

    [TestMethod]
    public async Task ALaterSignInWithOtherRolesReplacesThemAndOneWithTheSameRolesWritesNothing()
    {
        var store = new FakeUserStore();
        await Registration(store).RegisterAsync(ObjectId, [AppRoles.Approver], CancellationToken.None);

        await Registration(store).RegisterAsync(ObjectId, [AppRoles.Requester], CancellationToken.None);
        var savesAfterChange = store.SaveCalls;
        await Registration(store).RegisterAsync(ObjectId, [AppRoles.Requester], CancellationToken.None);

        Assert.AreEqual(UserRoles.Requester, store.Saved.Single().RolesAtLastSignIn);
        Assert.AreEqual(2, savesAfterChange);
        Assert.AreEqual(2, store.SaveCalls, "The same roles again changed nothing to save.");
    }

    [TestMethod]
    public async Task ARoleWriteThatMeetsASignOutIsReadAndWrittenAgain()
    {
        var store = new FakeUserStore();
        await Registration(store).RegisterAsync(ObjectId, [], CancellationToken.None);
        store.ConflictsBeforeSaving = 1;

        await Registration(store).RegisterAsync(ObjectId, [AppRoles.Admin], CancellationToken.None);

        Assert.AreEqual(UserRoles.Admin, store.Saved.Single().RolesAtLastSignIn);
        Assert.AreEqual(3, store.SaveCalls, "The registration, the save that met the sign-out and the one after it.");
    }

    [TestMethod]
    public async Task ASignInWithoutAnAppRoleClearsAKnownUsersStoredRoles()
    {
        var store = new FakeUserStore();
        await Registration(store).RegisterAsync(ObjectId, [AppRoles.Approver], CancellationToken.None);

        await Registration(store).RecordSignInWithoutAppRoleAsync(ObjectId, CancellationToken.None);

        Assert.AreEqual(UserRoles.None, Assert.ContainsSingle(store.Saved).RolesAtLastSignIn);
    }

    [TestMethod]
    public async Task ASignInWithoutAnAppRoleAddsNoUserAndWritesNothingForAnUnknownOne()
    {
        var store = new FakeUserStore();

        await Registration(store).RecordSignInWithoutAppRoleAsync(ObjectId, CancellationToken.None);

        Assert.IsEmpty(store.Saved);
        Assert.AreEqual(0, store.SaveCalls);
    }

    [TestMethod]
    public void TheDecidingRolesAreThoseTheAuthorizationTableLetsApprove() =>
        Assert.AreEqual(SignInRoles.From(AuthorizationTable.Rows[AppAction.ApproveRequest]), SignInRoles.Deciding);

    private static UserRegistration Registration(FakeUserStore store) => new(store, store, new FakeTimeProvider(Now));

    /// <summary>
    /// Honours the real contract: a pending row gets its key on save, a second row with the same object ID is a duplicate key,
    /// and a stale row fails its save on its Version, dropping what was loaded.
    /// </summary>
    private sealed class FakeUserStore : IUserRepository, IUnitOfWork
    {
        private readonly Dictionary<Guid, int> _committed = [];
        private readonly Dictionary<int, User> _rows = [];
        private readonly Dictionary<int, UserRoles> _committedRoles = [];
        private readonly List<User> _pending = [];

        public List<User> Saved { get; } = [];

        public int SaveCalls { get; private set; }

        public int ConflictsBeforeSaving { get; set; }

        public (Guid ObjectId, int UserId)? CommitBeforeNextSave { get; set; }

        public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken)
        {
            if (!_committed.TryGetValue(objectId, out var userId))
            {
                return Task.FromResult(default(TResult));
            }

            var committed = User.Register(objectId, _committedRoles[userId], Now);
            typeof(User).GetProperty(nameof(User.Id))!.SetValue(committed, userId);
            return Task.FromResult<TResult?>(selector.Compile()(committed));
        }

        public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Registration looks users up by object ID only.");

        public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken) => Task.FromResult(_rows.GetValueOrDefault(userId));

        public void Add(User user) => _pending.Add(user);

        public Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Registration lists no users.");

        public Task SaveAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            if (CommitBeforeNextSave is { } other)
            {
                var row = User.Register(other.ObjectId, UserRoles.None, Now);
                typeof(User).GetProperty(nameof(User.Id))!.SetValue(row, other.UserId);
                _committed[other.ObjectId] = other.UserId;
                _rows[other.UserId] = row;
                _committedRoles[other.UserId] = row.RolesAtLastSignIn;
                CommitBeforeNextSave = null;
            }

            if (ConflictsBeforeSaving > 0)
            {
                ConflictsBeforeSaving--;
                foreach (var (id, row) in _rows)
                {
                    typeof(User).GetProperty(nameof(User.RolesAtLastSignIn))!.SetValue(row, _committedRoles[id]);
                }

                throw new DomainException(PersistenceErrorCodes.ConcurrencyConflict, DomainErrorKind.Conflict, "The row was changed by someone else.");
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
                _rows[user.Id] = user;
                Saved.Add(user);
            }

            foreach (var (id, row) in _rows)
            {
                _committedRoles[id] = row.RolesAtLastSignIn;
            }

            _pending.Clear();
            return Task.CompletedTask;
        }

        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Registration saves once; it never needs a transaction.");
    }
}
