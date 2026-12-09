using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

/// <summary>
/// The request, project, preview and audit tables as one database: what a transaction changed is undone when it throws,
/// audit entries are seen only once committed, and the unique indexes the services rely on refuse a duplicate on save.
/// </summary>
internal sealed partial class FakeRequestStore :
    IChangeRequestRepository, IProjectRepository, IProjectEnvironmentRepository, IProjectMemberRepository, IPreviewRunRepository, IAuditEntryRepository, INotificationRepository, IRunVerificationRepository, IPlatformRunRepository, IUnitOfWork
{
    private readonly List<ChangeRequest> _pendingRequests = [];
    private readonly List<AuditEntry> _pendingAudit = [];
    private readonly List<AuditEntry> _uncommittedAudit = [];
    private readonly List<Notification> _pendingNotifications = [];
    private readonly List<Notification> _uncommittedNotifications = [];
    private int _transactions;
    private int _nextRequestId = 40;
    private int _nextChildId = 1;

    public List<Project> Projects { get; } = [];

    public List<ProjectEnvironment> Environments { get; } = [];

    /// <summary>The members' object IDs and their projects, as the ProjectMembers table holds them.</summary>
    public List<(int ProjectId, Guid MemberObjectId)> Members { get; } = [];

    public List<ChangeRequest> Requests { get; } = [];

    public List<PreviewRun> Runs { get; } = [];

    /// <summary>Committed entries only.</summary>
    public List<AuditEntry> Audit { get; } = [];

    /// <summary>Committed notifications only.</summary>
    public List<Notification> Notifications { get; } = [];

    public int Commits { get; private set; }

    /// <summary>What each save found: whether a transaction was open, each request's status, and every audit entry added so far.</summary>
    public List<SaveSeen> Saves { get; } = [];

    /// <summary>Plays another session that took a unique key first: the next transaction fails on its last save and rolls back.</summary>
    public bool DuplicateOnNextCommit { get; set; }

    /// <summary>Plays a commit whose answer was lost: the next transaction commits, and its operation runs again as the execution strategy would.</summary>
    public bool LoseNextCommitAnswer { get; set; }

    /// <summary>Plays a database that fails every read of whom to tell outside a transaction, as one that went away after a commit would.</summary>
    public Exception? RecipientsReadFailsOutsideTransactions { get; set; }

    public void Add(ChangeRequest request) => _pendingRequests.Add(request);

    public void Add(AuditEntry entry) => _pendingAudit.Add(entry);

    public Task<bool> ExistsAsync(Guid creationKey, CancellationToken cancellationToken) => Task.FromResult(Audit.Any(a => a.CreationKey == creationKey));

    public Task<TResult?> GetByCreationKeyAsync<TResult>(Guid creationKey, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Audit.Where(a => a.CreationKey == creationKey).AsQueryable().Select(selector).FirstOrDefault());

    public Task<ChangeRequest?> GetForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.FirstOrDefault(r => r.Id == changeRequestId));

    public Task<ChangeRequest?> GetForUpdateWithVersionsAsync(int changeRequestId, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.FirstOrDefault(r => r.Id == changeRequestId));

    public Task<ChangeRequest?> GetForUpdateWithRunsAsync(int changeRequestId, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.FirstOrDefault(r => r.Id == changeRequestId));

    public Task<ChangeRequest?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.FirstOrDefault(r => r.CreationKey == creationKey));

    public Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        GetVisibleAsync(changeRequestId, RequestScope.All, selector, cancellationToken);

    public Task<TResult?> GetVisibleAsync<TResult>(int changeRequestId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Visible(scope).Where(r => r.Id == changeRequestId).AsQueryable().Select(selector).FirstOrDefault());

    public Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Requests.Where(r => r.ProjectId == projectId).OrderByDescending(r => r.Id).Take(ChangeRequest.ListMaxCount + 1).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<TResult>> ListRequestedByAsync<TResult>(int requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Visible(scope).Where(r => r.RequesterUserId == requesterUserId).OrderByDescending(r => r.Id)
            .Take(ChangeRequest.ListMaxCount + 1).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<TResult>> ListAwaitingDecisionAsync<TResult>(int approverUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Visible(scope)
            .Where(r => r.Status == ChangeRequestStatus.Submitted && r.RequesterUserId != approverUserId && r.FirstApproverUserId != approverUserId)
            .OrderBy(r => r.Id).Take(ChangeRequest.ListMaxCount + 1).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<TResult>> ListInStatusAsync<TResult>(ChangeRequestStatus status, int? requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Visible(scope)
            .Where(r => r.Status == status && (requesterUserId is null || r.RequesterUserId == requesterUserId))
            .OrderBy(r => r.Id).Take(ChangeRequest.ListMaxCount + 1).AsQueryable().Select(selector)]);

    // This store stamps no modification time: a request's creation time stands in for it, as the projection's fallback does.
    public Task<IReadOnlyList<TResult>> ListInStatusByLastChangeAsync<TResult>(ChangeRequestStatus status, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Visible(scope).Where(r => r.Status == status)
            .OrderByDescending(r => r.ModifiedAtUtc ?? r.CreatedAtUtc).ThenByDescending(r => r.Id).Take(ChangeRequest.ListMaxCount + 1).AsQueryable().Select(selector)]);

    public Task<bool> AnyInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) => Task.FromResult(Requests.Any(r => r.EnvironmentId == environmentId));

    public Task<bool> AnyOpenInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.Any(r => r.EnvironmentId == environmentId && ChangeRequest.OpenStatuses.Contains(r.Status)));

    public Task<bool> AnyOpenOnStackAsync(int environmentId, string stackKey, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.Any(r => r.EnvironmentId == environmentId && r.StackKey == stackKey && ChangeRequest.OpenStatuses.Contains(r.Status)));

    public Task<bool> AnyRunOnStackAfterAsync(int environmentId, string stackKey, int exceptChangeRequestId, DateTimeOffset afterUtc, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.Any(r => r.EnvironmentId == environmentId && r.StackKey == stackKey && r.Id != exceptChangeRequestId && r.Runs.Any(run => run.MarkedAtUtc > afterUtc)));

    Task<Project?> IProjectRepository.GetForUpdateAsync(int projectId, CancellationToken cancellationToken) =>
        Task.FromResult(Projects.FirstOrDefault(p => p.Id == projectId));

    Task<ProjectEnvironment?> IProjectEnvironmentRepository.GetForUpdateAsync(int environmentId, CancellationToken cancellationToken) =>
        Task.FromResult(Environments.FirstOrDefault(e => e.Id == environmentId));

    public Task<bool> IsMemberAsync(int projectId, Guid memberObjectId, CancellationToken cancellationToken) =>
        Task.FromResult(Members.Contains((projectId, memberObjectId)));

    public Task<TResult?> GetLatestForVersionAsync<TResult>(int changeRequestId, int versionNumber, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.Where(r => r.ChangeRequestId == changeRequestId && r.VersionNumber == versionNumber)
            .OrderByDescending(r => r.Id).AsQueryable().Select(selector).FirstOrDefault());

    public Task<IReadOnlyList<TResult>> ListLatestForVersionsAsync<TResult>(
        IReadOnlyDictionary<int, int> versionNumberByRequestId, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Runs
            .Where(r => versionNumberByRequestId.TryGetValue(r.ChangeRequestId, out var number) && number == r.VersionNumber
                && !Runs.Any(newer => newer.ChangeRequestId == r.ChangeRequestId && newer.VersionNumber == r.VersionNumber && newer.Id > r.Id))
            .OrderBy(r => r.ChangeRequestId).Take(ChangeRequest.ListMaxCount).AsQueryable().Select(selector)]);

    public void AddRun(PreviewRun run)
    {
        typeof(PreviewRun).GetProperty(nameof(PreviewRun.Id))!.SetValue(run, Runs.Count + 1);
        Runs.Add(run);
    }

    public Task SaveAsync(CancellationToken cancellationToken)
    {
        Saves.Add(new SaveSeen(_transactions > 0, [.. Requests.Select(r => (r.Id, r.Status))], [.. Audit.Concat(_uncommittedAudit).Concat(_pendingAudit).Select(a => a.Action)]));
        foreach (var request in _pendingRequests)
        {
            if (Requests.Any(r => r.CreationKey == request.CreationKey)
                || (Requests.Any(r => r.EnvironmentId == request.EnvironmentId && r.StackKey == request.StackKey && ChangeRequest.OpenStatuses.Contains(r.Status))))
            {
                throw Duplicate();
            }

            SetId(request, _nextRequestId++);
            Requests.Add(request);
        }

        _pendingRequests.Clear();
        // The filtered unique index on the open statuses: a request reopened onto a stack another request holds is refused.
        if (Requests.Where(r => ChangeRequest.OpenStatuses.Contains(r.Status)).GroupBy(r => (r.EnvironmentId, r.StackKey)).Any(g => g.Count() > 1))
        {
            throw Duplicate();
        }

        foreach (var request in Requests)
        {
            if (request.Versions.GroupBy(v => v.Number).Any(g => g.Count() > 1)
                || request.Decisions.GroupBy(d => (d.VersionNumber, d.ApproverUserId)).Any(g => g.Count() > 1)
                || request.Runs.GroupBy(run => (run.VersionNumber, run.Attempt)).Any(g => g.Count() > 1))
            {
                throw Duplicate();
            }

            foreach (var version in request.Versions.Where(v => v.Id == 0))
            {
                typeof(ChangeRequestVersion).GetProperty(nameof(ChangeRequestVersion.Id))!.SetValue(version, _nextChildId++);
            }

            foreach (var run in request.Runs.Where(run => run.Id == 0))
            {
                typeof(ChangeRequestRun).GetProperty(nameof(ChangeRequestRun.Id))!.SetValue(run, _nextChildId++);
            }
        }

        foreach (var entry in _pendingAudit)
        {
            if (Audit.Concat(_uncommittedAudit).Any(a => a.CreationKey == entry.CreationKey))
            {
                throw Duplicate();
            }

            typeof(AuditEntry).GetProperty(nameof(AuditEntry.Id))!.SetValue(entry, _nextChildId++);
            _uncommittedAudit.Add(entry);
        }

        _pendingAudit.Clear();
        foreach (var notification in _pendingNotifications)
        {
            if (Notifications.Concat(_uncommittedNotifications).Any(n => n.SourceKind == notification.SourceKind && n.SourceId == notification.SourceId
                && n.RecipientUserId == notification.RecipientUserId && n.Type == notification.Type))
            {
                throw Duplicate();
            }

            typeof(Notification).GetProperty(nameof(Notification.Id))!.SetValue(notification, _nextChildId++);
            _uncommittedNotifications.Add(notification);
        }

        _pendingNotifications.Clear();
        SaveVerifications();
        SavePlatformRuns();
        if (_transactions == 0)
        {
            Commit();
        }

        return Task.CompletedTask;
    }

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        var requestsBefore = Requests.ToList();
        var rows = Requests.Cast<object>().Concat(Requests.SelectMany(r => r.Runs)).Concat(Environments).Concat(Verifications).Concat(PlatformRuns).Concat(Runs).Select(Row.Of).ToList();
        _transactions++;
        try
        {
            await operation(cancellationToken);
            if (DuplicateOnNextCommit)
            {
                DuplicateOnNextCommit = false;
                throw Duplicate();
            }

            await SaveAsync(cancellationToken);
        }
        catch
        {
            Requests.Clear();
            Requests.AddRange(requestsBefore);
            rows.ForEach(row => row.Restore());
            _pendingRequests.Clear();
            _pendingAudit.Clear();
            _uncommittedAudit.Clear();
            _pendingNotifications.Clear();
            _uncommittedNotifications.Clear();
            RollBackVerifications();
            RollBackPlatformRuns();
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

    public static void SetId(AuditableEntity entity, int id) => typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.Id))!.SetValue(entity, id);

    void IProjectRepository.Add(Project project) => throw new NotSupportedException();

    void IProjectRepository.Remove(Project project) => throw new NotSupportedException();

    Task<Project?> IProjectRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> AnyNamedAsync(string name, int exceptProjectId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<IReadOnlyList<TResult>> IProjectRepository.ListAsync<TResult>(Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Projects.OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Id).Take(Project.ListMaxCount + 1).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<TResult>> ListForMemberAsync<TResult>(Guid memberObjectId, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Projects.Where(p => Members.Contains((p.Id, memberObjectId))).OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Id)
            .Take(Project.ListMaxCount + 1).AsQueryable().Select(selector)]);

    Task<TResult?> IProjectRepository.GetAsync<TResult>(int projectId, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken) where TResult : default =>
        Task.FromResult(Projects.Where(p => p.Id == projectId).AsQueryable().Select(selector).FirstOrDefault());

    void IProjectEnvironmentRepository.Add(ProjectEnvironment environment) => throw new NotSupportedException();

    void IProjectEnvironmentRepository.Remove(ProjectEnvironment environment) => throw new NotSupportedException();

    Task<ProjectEnvironment?> IProjectEnvironmentRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<int> IProjectEnvironmentRepository.CountInProjectAsync(int projectId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<IReadOnlyList<TResult>> IProjectEnvironmentRepository.ListAsync<TResult>(Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Environments.OrderBy(e => e.ProjectId).ThenBy(e => e.Name, StringComparer.Ordinal).ThenBy(e => e.Id)
            .Take(ProjectEnvironment.ListMaxCount + 1).AsQueryable().Select(selector)]);

    Task<TResult?> IProjectEnvironmentRepository.GetAsync<TResult>(int environmentId, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken)
        where TResult : default =>
        Task.FromResult(Environments.Where(e => e.Id == environmentId).AsQueryable().Select(selector).FirstOrDefault());

    Task<IReadOnlyList<TResult>> IProjectRepository.ListAmongAsync<TResult>(IReadOnlyCollection<int> projectIds, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Projects.Where(p => projectIds.Contains(p.Id)).OrderBy(p => p.Id).Take(Project.ListMaxCount).AsQueryable().Select(selector)]);

    Task<IReadOnlyList<TResult>> IProjectEnvironmentRepository.ListInProjectsAsync<TResult>(
        IReadOnlyCollection<int> projectIds, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Environments.Where(e => projectIds.Contains(e.ProjectId)).OrderBy(e => e.ProjectId).ThenBy(e => e.Name, StringComparer.Ordinal).ThenBy(e => e.Id)
            .Take(ProjectEnvironment.ListMaxCount + 1).AsQueryable().Select(selector)]);

    Task<IReadOnlyList<TResult>> IProjectEnvironmentRepository.ListAmongAsync<TResult>(
        IReadOnlyCollection<int> environmentIds, RequestScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Environments
            .Where(e => environmentIds.Contains(e.Id) && scope.Kind switch
            {
                RequestScopeKind.All => true,
                RequestScopeKind.Member => Members.Contains((e.ProjectId, scope.MemberObjectId!.Value)),
                _ => false,
            })
            .OrderBy(e => e.Id).Take(ChangeRequest.ListMaxCount).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<TResult>> ListRequestEntriesAmongAsync<TResult>(IReadOnlyCollection<int> auditEntryIds, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Audit.Where(a => auditEntryIds.Contains(a.Id) && a.ChangeRequestId != null).OrderBy(a => a.Id)
            .Take(AuditEntry.RequestHistoryMaxCount).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<TResult>> ListVisibleAmongAsync<TResult>(
        IReadOnlyCollection<int> changeRequestIds, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Visible(scope).Where(r => changeRequestIds.Contains(r.Id)).OrderBy(r => r.Id).Take(ChangeRequest.ListMaxCount).AsQueryable().Select(selector)]);

    public void Add(Notification notification) => _pendingNotifications.Add(notification);

    public Task<IReadOnlyList<TResult>> ListLatestVisibleAsync<TResult>(
        int recipientUserId, RequestScope scope, bool withApprovalItems, Expression<Func<Notification, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Notifications
            .Where(n => n.RecipientUserId == recipientUserId && (withApprovalItems || n.Type != NotificationType.ApprovalNeeded) && Visible(scope).Any(r => r.Id == n.ChangeRequestId))
            .OrderByDescending(n => n.Id).Take(Notification.ListMaxCount + 1).AsQueryable().Select(selector)]);

    public Task<int> CountUnreadVisibleAsync(int recipientUserId, RequestScope scope, bool withApprovalItems, int upTo, CancellationToken cancellationToken) =>
        Task.FromResult(Notifications
            .Where(n => n.RecipientUserId == recipientUserId && n.ReadAtUtc is null && Visible(scope).Any(r => r.Id == n.ChangeRequestId
                && (n.Type != NotificationType.ApprovalNeeded
                    || (withApprovalItems && r.Status == ChangeRequestStatus.Submitted && r.RequesterUserId != recipientUserId && r.FirstApproverUserId != recipientUserId)))
                && (n.Type != NotificationType.ApprovalNeeded
                    || !Notifications.Any(newer => newer.RecipientUserId == recipientUserId && newer.Id > n.Id && newer.ChangeRequestId == n.ChangeRequestId
                        && newer.Type == NotificationType.ApprovalNeeded)))
            .Take(upTo).Count());

    public Task<int> MarkReadAsync(int notificationId, int recipientUserId, DateTimeOffset readAtUtc, CancellationToken cancellationToken) =>
        Task.FromResult(MarkRead(Notifications.Where(n => n.Id == notificationId && n.RecipientUserId == recipientUserId), readAtUtc));

    public Task<int> MarkAllReadAsync(int recipientUserId, int upToNotificationId, DateTimeOffset readAtUtc, CancellationToken cancellationToken) =>
        Task.FromResult(MarkRead(Notifications.Where(n => n.RecipientUserId == recipientUserId && n.Id <= upToNotificationId), readAtUtc));

    public Task<int> DeleteExpiredAsync(DateTimeOffset readBeforeUtc, DateTimeOffset createdBeforeUtc, int maxCount, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The cleanup has its own tests.");

    public Task<IReadOnlyList<int>> ListRecipientsOfSourceAsync(NotificationSource sourceKind, int sourceId, CancellationToken cancellationToken) =>
        Recipients(Notifications.Where(n => n.SourceKind == sourceKind && n.SourceId == sourceId));

    public Task<IReadOnlyList<int>> ListRecipientsOfRequestAsync(int changeRequestId, NotificationType type, CancellationToken cancellationToken) =>
        Recipients(Notifications.Where(n => n.ChangeRequestId == changeRequestId && n.Type == type));

    private Task<IReadOnlyList<int>> Recipients(IEnumerable<Notification> rows) =>
        _transactions == 0 && RecipientsReadFailsOutsideTransactions is { } failure
            ? Task.FromException<IReadOnlyList<int>>(failure)
            : Task.FromResult<IReadOnlyList<int>>([.. rows.Select(n => n.RecipientUserId).Distinct().Order().Take(Notification.MaxRecipientsPerSource)]);

    private static int MarkRead(IEnumerable<Notification> rows, DateTimeOffset readAtUtc)
    {
        var marked = rows.Where(n => n.ReadAtUtc is null || n.ReadAtUtc == readAtUtc).ToList();
        foreach (var notification in marked)
        {
            typeof(Notification).GetProperty(nameof(Notification.ReadAtUtc))!.SetValue(notification, readAtUtc);
        }

        return marked.Count;
    }

    public Task<IReadOnlyList<TResult>> ListLatestForChangeRequestAsync<TResult>(int changeRequestId, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Enumerable.Reverse(Audit).Where(a => a.ChangeRequestId == changeRequestId).Take(AuditEntry.RequestHistoryMaxCount + 1).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<InventoryGroupKey>> ListVisibleAmongAsync(InventoryScope scope, IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<SharedGroup>> ListSharedAmongAsync(IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<InventoryGroupKey>> ListGroupsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> AnyVisibleAsync(InventoryScope scope, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<TResult?> GetVisibleAsync<TResult>(int environmentId, InventoryScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Requests are seen through their own scope, never the inventory's.");

    void IProjectMemberRepository.Add(ProjectMember member) => throw new NotSupportedException();

    void IProjectMemberRepository.Remove(ProjectMember member) => throw new NotSupportedException();

    Task<ProjectMember?> IProjectMemberRepository.GetForUpdateAsync(int projectMemberId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<ProjectMember?> IProjectMemberRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<int> IProjectMemberRepository.CountInProjectAsync(int projectId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<IReadOnlyList<TResult>> IProjectMemberRepository.ListAsync<TResult>(Expression<Func<ProjectMember, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    void IPreviewRunRepository.Add(PreviewRun run) => throw new NotSupportedException("A request service never queues a preview.");

    Task<PreviewRun?> IPreviewRunRepository.GetForUpdateAsync(int previewRunId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<PreviewRun?> IPreviewRunRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<PreviewRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) => Task.FromResult(Runs.SingleOrDefault(r => r.ClaimKey == claimKey));

    public Task<PreviewRun?> GetOpenForVersionForUpdateAsync(int changeRequestId, int versionNumber, CancellationToken cancellationToken) => throw new NotSupportedException();

    // The verification tests queue no preview: their pass finds none to take.
    public Task<PreviewRun?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedRunIds, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.Status == PreviewRunStatus.Queued && r.ExpiresAtUtc - nowUtc >= PreviewRun.MinimumTimeToStart));

    Task<DateTimeOffset?> IPreviewRunRepository.GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Runs.Where(r => r.Status is PreviewRunStatus.Queued or PreviewRunStatus.Running).Select(r => (DateTimeOffset?)r.ExpiresAtUtc).Min());

    Task<IReadOnlyList<PreviewRun>> IPreviewRunRepository.ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PreviewRun>>([.. Runs.Where(r => r.Status is PreviewRunStatus.Queued or PreviewRunStatus.Running && r.ExpiresAtUtc <= nowUtc)]);

    public Task<int> CountOpenRequestedByAsync(int requestedByUserId, DateTimeOffset nowUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    private static DomainException Duplicate() => new(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");

    private IEnumerable<ChangeRequest> Visible(RequestScope scope) => scope.Kind switch
    {
        RequestScopeKind.All => Requests,
        RequestScopeKind.Member => Requests.Where(r => Members.Contains((r.ProjectId, scope.MemberObjectId!.Value))),
        _ => [],
    };

    private void Commit()
    {
        Audit.AddRange(_uncommittedAudit);
        _uncommittedAudit.Clear();
        Notifications.AddRange(_uncommittedNotifications);
        _uncommittedNotifications.Clear();
        _uncommittedVerifications.Clear();
        _uncommittedPlatformRuns.Clear();
        Commits++;
    }

    // Every field of an entity and of the lists it holds, so a rolled-back transaction undoes changes made in place.
    private sealed class Row
    {
        private readonly object _entity;
        private readonly List<(FieldInfo Field, object? Value, object[]? Items)> _values = [];

        private Row(object entity)
        {
            _entity = entity;
            for (var type = entity.GetType(); type is not null; type = type.BaseType)
            {
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    var value = field.GetValue(entity);
                    _values.Add((field, value, value is IList list and not Array ? [.. list.Cast<object>()] : null));
                }
            }
        }

        public static Row Of(object entity) => new(entity);

        public void Restore()
        {
            foreach (var (field, value, items) in _values)
            {
                if (items is not null && value is IList list)
                {
                    list.Clear();
                    foreach (var item in items)
                    {
                        list.Add(item);
                    }
                }

                field.SetValue(_entity, value);
            }
        }
    }
}

internal sealed record SaveSeen(bool InTransaction, IReadOnlyList<(int Id, ChangeRequestStatus Status)> Requests, IReadOnlyList<string> AuditActions);

internal sealed class RequestUser(int userId, params string[] roles) : ICurrentUser
{
    public int UserId => userId;

    public Guid ObjectId { get; } = ObjectIdOf(userId);

    public static Guid ObjectIdOf(int userId) => new(userId, 0, 0, [0, 0, 0, 0, 0, 0, 0, 2]);

    public IReadOnlyList<string> Roles => roles;
}

internal sealed class ListedRoles(params string[] roles) : IEntraDirectory
{
    public Task<EntraAccount?> FindAccountAsync(Guid objectId, EntraApplication application, CancellationToken cancellationToken) =>
        Task.FromResult<EntraAccount?>(new EntraAccount(AccountEnabled: true, roles));
}

/// <summary>The guard never revokes here: Entra ID still allows every action these tests demand.</summary>
internal sealed class NoUsers : IUserRepository
{
    public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Add(User user) => throw new NotSupportedException();

    public Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<int>>([]);
}

/// <summary>The users table as far as choosing approvers goes: who signed in last with which roles.</summary>
internal sealed class SignedInUsers : IUserRepository
{
    public Dictionary<int, UserRoles> Roles { get; } = [];

    public Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<int>>([.. Roles.Where(user => (user.Value & roles) != UserRoles.None).Select(user => user.Key).Order().Take(maxCount)]);

    public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Add(User user) => throw new NotSupportedException();
}

/// <summary>Azure's name check: answers available unless told otherwise, and records every name it was asked about.</summary>
internal sealed class FakeNameCheck : Application.Azure.Names.IAzureNameCheck
{
    public Application.Azure.Names.NameCheckResult Answer { get; set; } = Application.Azure.Names.NameCheckResult.Available;

    /// <summary>When set, the check waits on it instead of answering, as an Azure that doesn't reply.</summary>
    public TaskCompletionSource<Application.Azure.Names.NameCheckResult>? Held { get; set; }

    public List<(Decasoft.DevOpsPlatform.Domain.Blueprints.GlobalNameKind Kind, Application.Azure.ResourceGroupScope Scope, string Name)> Calls { get; } = [];

    public async Task<Application.Azure.Names.NameCheckResult> CheckAsync(
        Decasoft.DevOpsPlatform.Domain.Blueprints.GlobalNameKind kind, Application.Azure.ResourceGroupScope scope, string name, CancellationToken cancellationToken)
    {
        Calls.Add((kind, scope, name));
        return Held is { } held ? await held.Task.WaitAsync(cancellationToken).ConfigureAwait(false) : Answer;
    }
}
