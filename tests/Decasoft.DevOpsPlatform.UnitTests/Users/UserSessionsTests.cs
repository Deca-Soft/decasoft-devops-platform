using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Users;

[TestClass]
public sealed class UserSessionsTests
{
    private const int UserId = 7;
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task ASignOutRacingFourOthersReadsAgainEachTimeAndStoresItsOwnMoment()
    {
        var store = new FakeUserStore { ConflictsBeforeSaving = 4, CommittedRevokedAtUtc = Now.AddSeconds(-1) };

        await Sessions(store).RevokeAllAsync(UserId, SessionEndReason.SignedOut, CancellationToken.None);

        Assert.AreEqual(5, store.Loads);
        Assert.AreEqual(Now, store.CommittedRevokedAtUtc);
    }

    [TestMethod]
    public async Task ASignOutThatConflictsOnEveryAttemptFailsWithTheConflict()
    {
        var store = new FakeUserStore { ConflictsBeforeSaving = 5 };

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Sessions(store).RevokeAllAsync(UserId, SessionEndReason.SignedOut, CancellationToken.None));

        Assert.AreEqual(PersistenceErrorCodes.ConcurrencyConflict, error.Code);
        Assert.AreEqual(5, store.Loads);
        Assert.IsNull(store.CommittedRevokedAtUtc);
    }

    [TestMethod]
    public async Task ASignOutTellsTheUsersCircuitsTheMomentItSaved()
    {
        var store = new FakeUserStore { ConflictsBeforeSaving = 1 };
        var heard = new List<SessionsRevoked>();
        var sessionEnds = Notifier();
        using var subscription = sessionEnds.Subscribe(heard.Add);

        await Sessions(store, sessionEnds).RevokeAllAsync(UserId, SessionEndReason.SignedOut, CancellationToken.None);

        Assert.AreEqual(new SessionsRevoked(UserId, Now, SessionEndReason.SignedOut), Assert.ContainsSingle(heard), "Told once, after the attempt that saved.");
    }

    [TestMethod]
    public async Task ASignOutBehindALaterOneTellsTheLaterStampTheRowKept()
    {
        var store = new FakeUserStore { CommittedRevokedAtUtc = Now.AddSeconds(5) };
        var heard = new List<SessionsRevoked>();
        var sessionEnds = Notifier();
        using var subscription = sessionEnds.Subscribe(heard.Add);

        await Sessions(store, sessionEnds).RevokeAllAsync(UserId, SessionEndReason.SignedOut, CancellationToken.None);

        Assert.AreEqual(new SessionsRevoked(UserId, Now.AddSeconds(5), SessionEndReason.SignedOut), Assert.ContainsSingle(heard));
    }

    [TestMethod]
    public async Task ASignOutThatNeverSavesTellsNoCircuit()
    {
        var store = new FakeUserStore { ConflictsBeforeSaving = 5 };
        var heard = new List<SessionsRevoked>();
        var sessionEnds = Notifier();
        using var subscription = sessionEnds.Subscribe(heard.Add);

        await Assert.ThrowsExactlyAsync<DomainException>(() => Sessions(store, sessionEnds).RevokeAllAsync(UserId, SessionEndReason.SignedOut, CancellationToken.None));

        Assert.IsEmpty(heard);
    }

    [TestMethod]
    public async Task ASignOutOfAnUnknownUserTellsNoCircuit()
    {
        var store = new FakeUserStore { HasNoUser = true };
        var heard = new List<SessionsRevoked>();
        var sessionEnds = Notifier();
        using var subscription = sessionEnds.Subscribe(heard.Add);

        await Sessions(store, sessionEnds).RevokeAllAsync(UserId, SessionEndReason.SignedOut, CancellationToken.None);

        Assert.IsEmpty(heard);
    }

    [TestMethod]
    public void ASignOutStampedEarlierThanTheStoredOneNeverReopensSessions()
    {
        var user = User.Register(Guid.Parse("33333333-3333-3333-3333-333333333333"), UserRoles.None, Now);
        user.RevokeSessions(Now.AddSeconds(5));

        user.RevokeSessions(Now);

        Assert.AreEqual(Now.AddSeconds(5), user.SessionsRevokedAtUtc);
        Assert.AreEqual(2, user.Version);
    }

    private static UserSessions Sessions(FakeUserStore store, SessionEndNotifier? sessionEnds = null) =>
        new(store, store, sessionEnds ?? Notifier(), new FakeTimeProvider(Now));

    private static SessionEndNotifier Notifier() => new(NullLogger<SessionEndNotifier>.Instance);

    /// <summary>Each load is a fresh copy of the committed row; a conflicting save stores nothing, as the database would.</summary>
    private sealed class FakeUserStore : IUserRepository, IUnitOfWork
    {
        private User? _loaded;

        public int ConflictsBeforeSaving { get; set; }

        public DateTimeOffset? CommittedRevokedAtUtc { get; set; }

        public int Loads { get; private set; }

        public bool HasNoUser { get; init; }

        public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Signing out looks the user up by id.");

        public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Signing out loads the user for update.");

        public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken)
        {
            Loads++;
            if (HasNoUser)
            {
                return Task.FromResult<User?>(null);
            }

            var user = User.Register(Guid.Parse("33333333-3333-3333-3333-333333333333"), UserRoles.None, Now.AddDays(-1));
            typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, userId);
            if (CommittedRevokedAtUtc is { } committed)
            {
                user.RevokeSessions(committed);
            }

            _loaded = user;
            return Task.FromResult<User?>(user);
        }

        public void Add(User user) => throw new NotSupportedException("Signing out adds no user.");

        public Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken) => throw new NotSupportedException("Signing out lists no users.");

        public Task SaveAsync(CancellationToken cancellationToken)
        {
            if (ConflictsBeforeSaving > 0)
            {
                ConflictsBeforeSaving--;
                _loaded = null;
                throw new DomainException(PersistenceErrorCodes.ConcurrencyConflict, DomainErrorKind.Conflict, "The row was changed by someone else.");
            }

            CommittedRevokedAtUtc = _loaded?.SessionsRevokedAtUtc;
            return Task.CompletedTask;
        }

        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Signing out saves once.");
    }
}
