using System.Linq.Expressions;
using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.UnitTests.Previews;

/// <summary>
/// The preview tables, the request and environment it reads and the audit ledger, as one database: rows added in a
/// transaction are seen by others only once it commits, and an operation that throws leaves no added or changed row behind.
/// </summary>
internal sealed class FakePreviewStore : IPreviewRunRepository, IChangeRequestRepository, IProjectEnvironmentRepository, IAuditEntryRepository, INotificationRepository, IUnitOfWork
{
    private readonly List<PreviewRun> _pendingRuns = [];
    private readonly List<AuditEntry> _pendingAudit = [];
    private readonly List<AuditEntry> _uncommittedAudit = [];
    private readonly List<Notification> _pendingNotifications = [];
    private readonly List<Notification> _uncommittedNotifications = [];
    private int _transactions;
    private int _nextRunId = 1;
    private int _nextAuditId = 1;

    public List<ChangeRequest> Requests { get; } = [];

    public List<PreviewRun> Runs { get; } = [];

    public List<ProjectEnvironment> Environments { get; } = [];

    /// <summary>The members' object IDs and their projects, as the ProjectMembers table holds them.</summary>
    public List<(int ProjectId, Guid MemberObjectId)> Members { get; } = [];

    /// <summary>Plays a commit that fails after the operation ran: the transaction rolls back and the error reaches the caller.</summary>
    public bool FailNextCommit { get; set; }

    /// <summary>Plays a commit whose answer was lost: the next transaction commits, and its operation runs again as the execution strategy would.</summary>
    public bool LoseNextCommitAnswer { get; set; }

    /// <summary>Plays a database that fails every read of whom to tell outside a transaction, as one that went away after a commit would.</summary>
    public Exception? RecipientsReadFailsOutsideTransactions { get; set; }

    /// <summary>Committed entries only.</summary>
    public List<AuditEntry> Audit { get; } = [];

    /// <summary>Committed notifications only.</summary>
    public List<Notification> Notifications { get; } = [];

    public int Commits { get; private set; }

    /// <summary>Runs once, at the next save that inserts a run: another caller's commit landing between this one's read and its insert.</summary>
    public Action? BeforeNextRunInsert { get; set; }

    public void Add(PreviewRun run) => _pendingRuns.Add(run);

    public void Add(AuditEntry entry) => _pendingAudit.Add(entry);

    public Task<bool> ExistsAsync(Guid creationKey, CancellationToken cancellationToken) => Task.FromResult(Audit.Any(a => a.CreationKey == creationKey));

    public Task<TResult?> GetByCreationKeyAsync<TResult>(Guid creationKey, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Audit.Where(a => a.CreationKey == creationKey).AsQueryable().Select(selector).FirstOrDefault());

    public Task<IReadOnlyList<TResult>> ListLatestForChangeRequestAsync<TResult>(int changeRequestId, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListRequestEntriesAmongAsync<TResult>(IReadOnlyCollection<int> auditEntryIds, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<TResult>> IProjectEnvironmentRepository.ListInProjectsAsync<TResult>(IReadOnlyCollection<int> projectIds, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<TResult>> IProjectEnvironmentRepository.ListAmongAsync<TResult>(
        IReadOnlyCollection<int> environmentIds, DevOpsPlatform.Domain.Requests.RequestScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    Task<TResult?> IProjectEnvironmentRepository.GetAsync<TResult>(int environmentId, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken)
        where TResult : default => throw new NotSupportedException();

    public Task<PreviewRun?> GetForUpdateAsync(int previewRunId, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.Id == previewRunId));

    public Task<PreviewRun?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.CreationKey == creationKey));

    public Task<PreviewRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.ClaimKey == claimKey));

    public Task<PreviewRun?> GetOpenForVersionForUpdateAsync(int changeRequestId, int versionNumber, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.ChangeRequestId == changeRequestId && r.VersionNumber == versionNumber && IsOpen(r)));

    public Task<PreviewRun?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedRunIds, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.Where(r => (r.Status == PreviewRunStatus.Queued || (r.Status == PreviewRunStatus.Running && !skippedRunIds.Contains(r.Id))) && r.ExpiresAtUtc - nowUtc >= PreviewRun.MinimumTimeToStart).OrderBy(r => r.Id).FirstOrDefault());

    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Runs.Where(IsOpen).Select(r => (DateTimeOffset?)r.ExpiresAtUtc).Min());

    public Task<IReadOnlyList<PreviewRun>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PreviewRun>>([.. Runs
            .Where(r => r.Status is PreviewRunStatus.Queued or PreviewRunStatus.Running && r.ExpiresAtUtc <= nowUtc)
            .OrderBy(r => r.Id)
            .Take(PreviewRun.ExpiredBatchSize)]);

    public Task<int> CountOpenRequestedByAsync(int requestedByUserId, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.Count(r => r.Status is PreviewRunStatus.Queued or PreviewRunStatus.Running && r.RequestedByUserId == requestedByUserId && r.ExpiresAtUtc > nowUtc));

    public Task<TResult?> GetVisibleAsync<TResult>(int environmentId, InventoryScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Requests are seen through their own scope, never the inventory's.");

    public Task<IReadOnlyList<TResult>> ListVisibleAmongAsync<TResult>(IReadOnlyCollection<int> changeRequestIds, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Requests
            .Where(r => changeRequestIds.Contains(r.Id) && Sees(scope, r))
            .OrderBy(r => r.Id).Take(ChangeRequest.ListMaxCount).AsQueryable().Select(selector)]);

    public Task<TResult?> GetVisibleAsync<TResult>(int changeRequestId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.Where(r => r.Id == changeRequestId && Sees(scope, r)).AsQueryable().Select(selector).FirstOrDefault());

    public Task<TResult?> GetLatestForVersionAsync<TResult>(int changeRequestId, int versionNumber, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.Where(r => r.ChangeRequestId == changeRequestId && r.VersionNumber == versionNumber)
            .OrderByDescending(r => r.Id).AsQueryable().Select(selector).FirstOrDefault());

    public Task<IReadOnlyList<TResult>> ListLatestForVersionsAsync<TResult>(
        IReadOnlyDictionary<int, int> versionNumberByRequestId, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Runs
            .Where(r => versionNumberByRequestId.TryGetValue(r.ChangeRequestId, out var number) && number == r.VersionNumber
                && !Runs.Any(newer => newer.ChangeRequestId == r.ChangeRequestId && newer.VersionNumber == r.VersionNumber && newer.Id > r.Id))
            .OrderBy(r => r.ChangeRequestId).Take(ChangeRequest.ListMaxCount).AsQueryable().Select(selector)]);

    public Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.Where(r => r.Id == changeRequestId).AsQueryable().Select(selector).FirstOrDefault());

    /// <summary>A run another caller queued and committed.</summary>
    public int AddCommitted(PreviewRun run)
    {
        typeof(PreviewRun).GetProperty(nameof(PreviewRun.Id))!.SetValue(run, _nextRunId++);
        Runs.Add(run);
        return run.Id;
    }

    public Task SaveAsync(CancellationToken cancellationToken)
    {
        if (_pendingRuns.Count > 0 && BeforeNextRunInsert is { } competitor)
        {
            BeforeNextRunInsert = null;
            competitor();
        }

        foreach (var run in _pendingRuns)
        {
            if (Runs.Any(r => r.CreationKey == run.CreationKey))
            {
                _pendingRuns.Clear();
                throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
            }

            // The filtered unique index on a version's open rows, expired or not.
            if (Runs.Any(r => r.ChangeRequestId == run.ChangeRequestId && r.VersionNumber == run.VersionNumber && IsOpen(r)))
            {
                _pendingRuns.Clear();
                throw new DomainException(PreviewErrorCodes.OpenRunExists, DomainErrorKind.Conflict, "The version already has an open preview.");
            }

            typeof(PreviewRun).GetProperty(nameof(PreviewRun.Id))!.SetValue(run, _nextRunId++);
            Runs.Add(run);
        }

        _pendingRuns.Clear();
        foreach (var entry in _pendingAudit)
        {
            typeof(AuditEntry).GetProperty(nameof(AuditEntry.Id))!.SetValue(entry, _nextAuditId++);
            _uncommittedAudit.Add(entry);
        }

        _pendingAudit.Clear();
        foreach (var notification in _pendingNotifications)
        {
            if (Notifications.Concat(_uncommittedNotifications).Any(n => n.SourceKind == notification.SourceKind && n.SourceId == notification.SourceId
                && n.RecipientUserId == notification.RecipientUserId && n.Type == notification.Type))
            {
                throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
            }

            typeof(Notification).GetProperty(nameof(Notification.Id))!.SetValue(notification, Notifications.Count + _uncommittedNotifications.Count + 1);
            _uncommittedNotifications.Add(notification);
        }

        _pendingNotifications.Clear();
        if (_transactions == 0)
        {
            Commit();
        }

        return Task.CompletedTask;
    }

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        var runsBefore = Runs.ToList();
        var rowsBefore = runsBefore.Select(RunRow.Of).ToList();
        _transactions++;
        try
        {
            await operation(cancellationToken);
            await SaveAsync(cancellationToken);
            if (FailNextCommit)
            {
                FailNextCommit = false;
                throw new InvalidOperationException("The commit failed.");
            }
        }
        catch
        {
            Runs.Clear();
            Runs.AddRange(runsBefore);
            rowsBefore.ForEach(row => row.Restore());
            _pendingRuns.Clear();
            _pendingAudit.Clear();
            _uncommittedAudit.Clear();
            _pendingNotifications.Clear();
            _uncommittedNotifications.Clear();
            throw;
        }
        finally
        {
            _transactions--;
        }

        Commit();
        if (LoseNextCommitAnswer)
        {
            LoseNextCommitAnswer = false;
            await ExecuteInTransactionAsync(operation, cancellationToken);
        }
    }

    private static bool IsOpen(PreviewRun run) => run.Status is PreviewRunStatus.Queued or PreviewRunStatus.Running;

    // The scope as the SQL repository applies it to requests: a member sees the requests of their projects.
    private bool Sees(RequestScope scope, ChangeRequest request) => scope.Kind switch
    {
        RequestScopeKind.All => true,
        RequestScopeKind.Member => Members.Contains((request.ProjectId, scope.MemberObjectId!.Value)),
        _ => false,
    };

    private void Commit()
    {
        Audit.AddRange(_uncommittedAudit);
        _uncommittedAudit.Clear();
        Notifications.AddRange(_uncommittedNotifications);
        _uncommittedNotifications.Clear();
        Commits++;
    }

    void IChangeRequestRepository.Add(ChangeRequest request) => throw new NotSupportedException();

    public void Add(Notification notification) => _pendingNotifications.Add(notification);

    public Task<IReadOnlyList<TResult>> ListLatestVisibleAsync<TResult>(
        int recipientUserId, RequestScope scope, bool withApprovalItems, Expression<Func<Notification, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<int> CountUnreadVisibleAsync(int recipientUserId, RequestScope scope, bool withApprovalItems, int upTo, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<int> MarkReadAsync(int notificationId, int recipientUserId, DateTimeOffset readAtUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> MarkAllReadAsync(int recipientUserId, int upToNotificationId, DateTimeOffset readAtUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> DeleteExpiredAsync(DateTimeOffset readBeforeUtc, DateTimeOffset createdBeforeUtc, int maxCount, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<int>> ListRecipientsOfSourceAsync(NotificationSource sourceKind, int sourceId, CancellationToken cancellationToken) =>
        _transactions == 0 && RecipientsReadFailsOutsideTransactions is { } failure
            ? Task.FromException<IReadOnlyList<int>>(failure)
            : Task.FromResult<IReadOnlyList<int>>([.. Notifications.Where(n => n.SourceKind == sourceKind && n.SourceId == sourceId)
                .Select(n => n.RecipientUserId).Distinct().Order().Take(Notification.MaxRecipientsPerSource)]);

    public Task<IReadOnlyList<int>> ListRecipientsOfRequestAsync(int changeRequestId, NotificationType type, CancellationToken cancellationToken) =>
        throw new NotSupportedException("A preview asks nobody to decide.");

    Task<ChangeRequest?> IChangeRequestRepository.GetForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ChangeRequest?> GetForUpdateWithVersionsAsync(int changeRequestId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<ChangeRequest?> IChangeRequestRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListRequestedByAsync<TResult>(int requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListAwaitingDecisionAsync<TResult>(int approverUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListInStatusAsync<TResult>(ChangeRequestStatus status, int? requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListInStatusByLastChangeAsync<TResult>(ChangeRequestStatus status, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> AnyOpenOnStackAsync(int environmentId, string stackKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> AnyRunOnStackAfterAsync(int environmentId, string stackKey, int exceptChangeRequestId, DateTimeOffset afterUtc, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ChangeRequest?> GetForUpdateWithRunsAsync(int changeRequestId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> AnyInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> AnyOpenInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) => throw new NotSupportedException();

    void IProjectEnvironmentRepository.Add(ProjectEnvironment environment) => throw new NotSupportedException();

    public void Remove(ProjectEnvironment environment) => throw new NotSupportedException();

    Task<ProjectEnvironment?> IProjectEnvironmentRepository.GetForUpdateAsync(int environmentId, CancellationToken cancellationToken) =>
        Task.FromResult(Environments.FirstOrDefault(e => e.Id == environmentId));

    Task<ProjectEnvironment?> IProjectEnvironmentRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> CountInProjectAsync(int projectId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListAsync<TResult>(Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<InventoryGroupKey>> ListVisibleAmongAsync(InventoryScope scope, IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<SharedGroup>> ListSharedAmongAsync(IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<InventoryGroupKey>> ListGroupsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> AnyVisibleAsync(InventoryScope scope, CancellationToken cancellationToken) => throw new NotSupportedException();

    // A run's every field as read, so a rolled-back transaction undoes changes made to a run in place, as the database does.
    private sealed class RunRow
    {
        private static readonly FieldInfo[] Fields = typeof(PreviewRun).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private readonly PreviewRun _run;
        private readonly object?[] _values;
        private readonly List<PreviewRunChange> _changes;

        private RunRow(PreviewRun run)
        {
            _run = run;
            _values = [.. Fields.Select(field => field.GetValue(run))];
            _changes = [.. run.Changes];
        }

        public static RunRow Of(PreviewRun run) => new(run);

        public void Restore()
        {
            for (var i = 0; i < Fields.Length; i++)
            {
                if (Fields[i].GetValue(_run) is List<PreviewRunChange> changes)
                {
                    changes.Clear();
                    changes.AddRange(_changes);
                }
                else
                {
                    Fields[i].SetValue(_run, _values[i]);
                }
            }
        }
    }
}

/// <summary>A preview that answers what it is told to, and records what the database held when Azure was called.</summary>
internal sealed class FakePreviewService(FakePreviewStore store) : IPreviewService
{
    public Func<PreparedDeployment, PreviewResult> Answer { get; set; } = _ => new PreviewResult([]);

    /// <summary>For each call, whether the queued run's audit entry was already committed.</summary>
    public List<bool> AuditCommittedAtCall { get; } = [];

    public List<PreparedDeployment> Calls { get; } = [];

    public Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken)
    {
        Calls.Add(deployment);
        AuditCommittedAtCall.Add(store.Audit.Any(a => a.Action == AuditEntry.ChangeRequestPreviewQueued
            && a.PreviewRunId is { } runId && store.Runs.Any(r => r.Id == runId && r.Status == PreviewRunStatus.Running)));
        return Task.FromResult(Answer(deployment));
    }
}

internal sealed class PreviewUser(int userId, params string[] roles) : ICurrentUser
{
    public int UserId => userId;

    public Guid ObjectId { get; } = ObjectIdOf(userId);

    public static Guid ObjectIdOf(int userId) => new(userId, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]);

    public IReadOnlyList<string> Roles => roles;
}

internal sealed class CountingTrigger : IPreviewQueueTrigger
{
    public int Requests { get; private set; }

    public void RequestRun() => Requests++;
}

/// <summary>What the preview job told the request pages, in order.</summary>
internal sealed class RecordingRequestEvents : Application.Requests.IRequestEventPublisher
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<Application.Requests.RequestEvent> _published = new();

    public IReadOnlyList<Application.Requests.RequestEvent> Published => [.. _published];

    public void PublishPreviewFinished(int changeRequestId) =>
        _published.Enqueue(new(Application.Requests.RequestEventKind.PreviewFinished, changeRequestId, Version: null, RequesterUserId: null));

    public void PublishVerificationChanged(int changeRequestId) =>
        _published.Enqueue(new(Application.Requests.RequestEventKind.VerificationChanged, changeRequestId, Version: null, RequesterUserId: null));

    public void PublishRequestChanged(int changeRequestId, int version, int requesterUserId) =>
        _published.Enqueue(new(Application.Requests.RequestEventKind.RequestChanged, changeRequestId, version, requesterUserId));

    /// <summary>Whom each publication of notifications named, in order; kept apart from the request events.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<IReadOnlyList<int>> NotifiedRecipients { get; } = new();

    public void PublishNotificationsChanged(IReadOnlyCollection<int> recipientUserIds)
    {
        if (recipientUserIds.Count > 0)
        {
            NotifiedRecipients.Enqueue([.. recipientUserIds]);
        }
    }
}

/// <summary>A RunVerifications table with no row: the preview tests' passes find no verification to take.</summary>
internal sealed class NoVerifications : IRunVerificationRepository
{
    public void Add(RunVerification verification) => throw new NotSupportedException("The preview tests queue no verification.");

    public Task<RunVerification?> GetForUpdateAsync(int runVerificationId, CancellationToken cancellationToken) => Task.FromResult<RunVerification?>(null);

    public Task<RunVerification?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) => Task.FromResult<RunVerification?>(null);

    public Task<RunVerification?> GetOpenForRequestForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) => Task.FromResult<RunVerification?>(null);

    public Task<RunVerification?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken) =>
        Task.FromResult<RunVerification?>(null);

    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(null);

    public Task<IReadOnlyList<RunVerification>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RunVerification>>([]);

    public Task<TResult?> GetLatestForRequestAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<TResult?>(default);

    public Task<IReadOnlyList<TResult>> ListLatestPerRunAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([]);
}

/// <summary>A store with no platform run: a preview pass finds none to step.</summary>
internal sealed class NoPlatformRuns : DevOpsPlatform.Domain.Requests.IPlatformRunRepository
{
    public void Add(DevOpsPlatform.Domain.Requests.PlatformRun run) => throw new NotSupportedException();

    public Task<DevOpsPlatform.Domain.Requests.PlatformRun?> GetForUpdateAsync(int platformRunId, CancellationToken cancellationToken) => Task.FromResult<DevOpsPlatform.Domain.Requests.PlatformRun?>(null);

    public Task<DevOpsPlatform.Domain.Requests.PlatformRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) => Task.FromResult<DevOpsPlatform.Domain.Requests.PlatformRun?>(null);

    public Task<DevOpsPlatform.Domain.Requests.PlatformRun?> GetNextToTakeForUpdateAsync(IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken) =>
        Task.FromResult<DevOpsPlatform.Domain.Requests.PlatformRun?>(null);

    public Task<bool> AnyOpenForRequestAsync(int changeRequestId, DateTimeOffset nowUtc, CancellationToken cancellationToken) => Task.FromResult(false);

    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(null);

    public Task<TResult?> GetLatestForRequestAsync<TResult>(int changeRequestId, System.Linq.Expressions.Expression<Func<DevOpsPlatform.Domain.Requests.PlatformRun, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<TResult?>(default);
}
