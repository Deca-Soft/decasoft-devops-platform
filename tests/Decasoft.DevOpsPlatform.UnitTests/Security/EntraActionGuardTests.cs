using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Security;

[TestClass]
public sealed class EntraActionGuardTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
    private static readonly EntraApplication Application = new(Guid.Parse("5a1f0c3e-7b2d-4e8f-9a6c-1d2e3f4a5b6c"), Guid.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa"));

    private readonly FakeCurrentUser _admin = new(AppRoles.Admin);
    private readonly SingleUserStore _store = new();
    private readonly RecordingLogger<EntraActionGuard> _logger = new();
    private readonly SessionEndNotifier _sessionEnds = new(new RecordingLogger<SessionEndNotifier>());

    // A request scope resolved from the token would outlive a role Entra ID removed.
    [TestMethod]
    public async Task AWriteActsOnlyOnTheTokensRolesThatEntraStillAssigns()
    {
        var user = new FakeCurrentUser(AppRoles.Admin, AppRoles.Approver, AppRoles.Requester);
        var directory = new ScriptedDirectory(new EntraAccount(AccountEnabled: true, [AppRoles.Requester, AppRoles.Approver, AppRoles.Viewer]));

        var roles = await Guard(directory, user).DemandAsync(AppAction.DraftRequest, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { AppRoles.Approver, AppRoles.Requester }, roles.ToArray());
    }

    [TestMethod]
    public async Task AReadAndAWriteWithTheCheckOffActOnTheTokensRoles()
    {
        var user = new FakeCurrentUser(AppRoles.Admin, AppRoles.Requester);
        var directory = new ScriptedDirectory(new EntraAccount(AccountEnabled: true, [AppRoles.Requester]));

        var read = await Guard(directory, user).DemandAsync(AppAction.ReadRequests, CancellationToken.None);
        var checkOff = await Guard(directory, user, new EntraCheckSettings(Application: null)).DemandAsync(AppAction.DraftRequest, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { AppRoles.Admin, AppRoles.Requester }, read.ToArray());
        CollectionAssert.AreEqual(new[] { AppRoles.Admin, AppRoles.Requester }, checkOff.ToArray());
        Assert.IsEmpty(directory.Calls);
    }

    [TestMethod]
    public async Task ADisabledAccountIsRefusedAndEverySessionOfItEnds()
    {
        var directory = new ScriptedDirectory(new EntraAccount(AccountEnabled: false, [AppRoles.Admin]));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        AssertRefusedAndRevoked(error);
    }

    [TestMethod]
    public async Task AnAccountEntraNoLongerHasIsRefusedAndEverySessionOfItEnds()
    {
        var directory = new ScriptedDirectory(account: null);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        AssertRefusedAndRevoked(error);
    }

    [TestMethod]
    public async Task AnAccountThatLostTheRoleTheActionNeedsIsRefusedAndEverySessionOfItEnds()
    {
        var directory = new ScriptedDirectory(new EntraAccount(AccountEnabled: true, [AppRoles.Viewer]));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        AssertRefusedAndRevoked(error);
    }

    [TestMethod]
    public async Task AnAccountWithNoAssignmentLeftIsRefusedAndEverySessionOfItEnds()
    {
        var directory = new ScriptedDirectory(new EntraAccount(AccountEnabled: true, []));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        AssertRefusedAndRevoked(error);
    }

    [TestMethod]
    public async Task AnAccountStillHoldingTheRoleMayActAndKeepsItsSessions()
    {
        var directory = new ScriptedDirectory(new EntraAccount(AccountEnabled: true, [AppRoles.Viewer, AppRoles.Admin]));

        await Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None);

        Assert.AreEqual((_admin.ObjectId, Application), Assert.ContainsSingle(directory.Calls));
        Assert.IsNull(_store.Stored.SessionsRevokedAtUtc);
    }

    [TestMethod]
    [DataRow(429)]
    [DataRow(503)]
    public async Task WhenEntraAnswersWithAnErrorTheActionIsRefusedAndNoSessionEnds(int statusCode)
    {
        var directory = new ScriptedDirectory(failure: new EntraDirectoryException(EntraDirectoryFailure.ErrorStatus, statusCode));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        Assert.AreEqual(AuthErrorCodes.AccountUnverified, error.Code);
        Assert.AreEqual(DomainErrorKind.Conflict, error.Kind);
        Assert.IsNull(_store.Stored.SessionsRevokedAtUtc, "Fails closed for the action only: an outage signs nobody out.");
        var entry = Assert.ContainsSingle(_logger.Entries);
        Assert.AreEqual(LogLevel.Warning, entry.Level);
        Assert.IsNull(entry.Exception, "Invariant 11: the kind and status, never the error's text.");
        Assert.AreEqual(statusCode, entry.State.Single(p => p.Key == "StatusCode").Value);
        Assert.AreEqual(nameof(EntraDirectoryFailure.ErrorStatus), entry.State.Single(p => p.Key == "Failure").Value?.ToString());
    }

    // With no status the cause is the inner error's type: a timeout, a refused connection or a credential that can't be built.
    [TestMethod]
    public async Task WhenEntraGivesNoAnswerTheLogNamesTheCauseByTypeOnly()
    {
        var directory = new ScriptedDirectory(failure: new EntraDirectoryException(EntraDirectoryFailure.NoAnswer, innerException: new HttpRequestException("user ana@contoso.example not reachable")));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        Assert.AreEqual(AuthErrorCodes.AccountUnverified, error.Code);
        Assert.IsNull(_store.Stored.SessionsRevokedAtUtc);
        var entry = Assert.ContainsSingle(_logger.Entries);
        Assert.AreEqual(LogLevel.Warning, entry.Level);
        Assert.IsNull(entry.Exception);
        Assert.AreEqual(nameof(HttpRequestException), entry.State.Single(p => p.Key == "ErrorType").Value);
        Assert.IsFalse(entry.State.Any(p => p.Value?.ToString()?.Contains("contoso", StringComparison.Ordinal) == true));
    }

    // Answers about another app or another tenant, or more assignments than read, can't prove anything; an operator must look.
    [TestMethod]
    [DataRow(EntraDirectoryFailure.OtherApplication)]
    [DataRow(EntraDirectoryFailure.TooManyAssignments)]
    public async Task AnAnswerThatCannotBeTrustedRefusesTheActionWithoutEndingSessionsAndLogsAnError(EntraDirectoryFailure failure)
    {
        var directory = new ScriptedDirectory(failure: new EntraDirectoryException(failure));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        Assert.AreEqual(AuthErrorCodes.AccountUnverified, error.Code);
        Assert.IsNull(_store.Stored.SessionsRevokedAtUtc);
        var entry = Assert.ContainsSingle(_logger.Entries);
        Assert.AreEqual(LogLevel.Error, entry.Level);
        Assert.AreEqual(failure.ToString(), entry.State.Single(p => p.Key == "Failure").Value?.ToString());
    }

    [TestMethod]
    public async Task AnyOtherDirectoryFailureAlsoRefusesTheActionWithoutEndingSessions()
    {
        var directory = new ScriptedDirectory(failure: new InvalidOperationException("Token for ana@contoso.example not issued."));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        Assert.AreEqual(AuthErrorCodes.AccountUnverified, error.Code);
        Assert.IsNull(_store.Stored.SessionsRevokedAtUtc);
        var entry = Assert.ContainsSingle(_logger.Entries);
        Assert.AreEqual(LogLevel.Warning, entry.Level);
        Assert.IsFalse(entry.State.Any(p => p.Value?.ToString()?.Contains("contoso", StringComparison.Ordinal) == true));
    }

    [TestMethod]
    public async Task AReadNeverAsksEntra()
    {
        var directory = new ScriptedDirectory(account: null);

        await Guard(directory).DemandAsync(AppAction.ReadInventory, CancellationToken.None);

        Assert.IsEmpty(directory.Calls);
    }

    [TestMethod]
    public async Task ATokenWithoutTheRoleIsForbiddenWithoutAskingEntra()
    {
        var directory = new ScriptedDirectory(new EntraAccount(AccountEnabled: true, [AppRoles.Admin]));
        var viewer = new FakeCurrentUser(AppRoles.Viewer);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory, viewer).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
        Assert.IsEmpty(directory.Calls);
        Assert.IsNull(_store.Stored.SessionsRevokedAtUtc);
    }

    [TestMethod]
    public async Task WithTheCheckOffTheActionGoesAheadWithoutAskingEntra()
    {
        var directory = new ScriptedDirectory(account: null);

        await Guard(directory, settings: new EntraCheckSettings(Application: null)).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None);

        Assert.IsEmpty(directory.Calls);
    }

    [TestMethod]
    public async Task TheRefusalStandsWhenEndingTheSessionsFails()
    {
        _store.SaveFailure = new TimeoutException("Server sql-secret did not answer.");
        var directory = new ScriptedDirectory(new EntraAccount(AccountEnabled: false, [AppRoles.Admin]));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        Assert.AreEqual(AuthErrorCodes.AccountRevoked, error.Code);
        Assert.IsNull(_store.Stored.SessionsRevokedAtUtc);
        var warning = Assert.ContainsSingle(_logger.Entries);
        Assert.AreEqual(LogLevel.Warning, warning.Level, "Nothing claims the sessions ended when the save failed.");
        Assert.AreEqual(nameof(TimeoutException), warning.State.Single(p => p.Key == "ErrorType").Value);
    }

    [TestMethod]
    public async Task ARefusalTellsTheUsersOpenCircuitsTheirSessionsEnded()
    {
        var heard = new List<SessionsRevoked>();
        using var subscription = _sessionEnds.Subscribe(heard.Add);
        var directory = new ScriptedDirectory(new EntraAccount(AccountEnabled: false, [AppRoles.Admin]));

        await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        Assert.AreEqual(new SessionsRevoked(_store.Stored.Id, Now, SessionEndReason.EntraRefused), Assert.ContainsSingle(heard));
    }

    [TestMethod]
    public async Task ARefusalWhoseRevocationFailedTellsNoCircuit()
    {
        var heard = new List<SessionsRevoked>();
        using var subscription = _sessionEnds.Subscribe(heard.Add);
        _store.SaveFailure = new TimeoutException("The database did not answer.");
        var directory = new ScriptedDirectory(new EntraAccount(AccountEnabled: false, [AppRoles.Admin]));

        await Assert.ThrowsExactlyAsync<DomainException>(() => Guard(directory).DemandAsync(AppAction.RequestInventoryScan, CancellationToken.None));

        Assert.IsEmpty(heard);
    }

    private void AssertRefusedAndRevoked(DomainException error)
    {
        Assert.AreEqual(AuthErrorCodes.AccountRevoked, error.Code);
        Assert.AreEqual(DomainErrorKind.Forbidden, error.Kind);
        Assert.AreEqual(Now, _store.Stored.SessionsRevokedAtUtc, "Every session begun before now ends: the circuit and the cookie sign out.");
        Assert.AreEqual(LogLevel.Information, Assert.ContainsSingle(_logger.Entries).Level);
    }

    private EntraActionGuard Guard(ScriptedDirectory directory, FakeCurrentUser? user = null, EntraCheckSettings? settings = null)
    {
        user ??= _admin;
        return new EntraActionGuard(
            new RoleAuthorizer(user),
            user,
            directory,
            new UserSessions(_store, _store, _sessionEnds, new FakeTimeProvider(Now)),
            settings ?? new EntraCheckSettings(Application),
            new StepUpCheck(new FakeStepUpEvidence(proof: null), new FakeTimeProvider(Now)),
            _logger);
    }

    private sealed class ScriptedDirectory(EntraAccount? account = null, Exception? failure = null) : IEntraDirectory
    {
        public List<(Guid ObjectId, EntraApplication Application)> Calls { get; } = [];

        public Task<EntraAccount?> FindAccountAsync(Guid objectId, EntraApplication application, CancellationToken cancellationToken)
        {
            Calls.Add((objectId, application));
            return failure is null ? Task.FromResult(account) : Task.FromException<EntraAccount?>(failure);
        }
    }

    /// <summary>The current user (id 1) as the database holds it; a save either keeps the loaded changes or fails.</summary>
    private sealed class SingleUserStore : IUserRepository, IUnitOfWork
    {
        public SingleUserStore()
        {
            Stored = User.Register(Guid.Parse("00000000-0000-0000-0000-000000000001"), UserRoles.None, Now.AddDays(-1));
            typeof(User).GetProperty(nameof(User.Id))!.SetValue(Stored, 1);
        }

        public User Stored { get; private set; }

        public Exception? SaveFailure { get; set; }

        private User? _loaded;

        public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken)
        {
            if (userId != Stored.Id)
            {
                return Task.FromResult<User?>(null);
            }

            var copy = User.Register(Stored.ObjectId, Stored.RolesAtLastSignIn, Stored.RegisteredAtUtc);
            typeof(User).GetProperty(nameof(User.Id))!.SetValue(copy, Stored.Id);
            _loaded = copy;
            return Task.FromResult<User?>(copy);
        }

        public void Add(User user) => throw new NotSupportedException();

        public Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SaveAsync(CancellationToken cancellationToken)
        {
            if (SaveFailure is { } failure)
            {
                return Task.FromException(failure);
            }

            Stored = _loaded ?? Stored;
            return Task.CompletedTask;
        }

        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
