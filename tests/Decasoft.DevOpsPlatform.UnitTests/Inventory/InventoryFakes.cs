using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Jobs;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

internal sealed class FakeInventoryStore : IInventoryItemRepository, IInventoryScanRepository, IInventoryRunRepository, IInventoryRemovalRefusalRepository, IAuditEntryRepository, IUnitOfWork, IProjectEnvironmentRepository
{
    private readonly List<InventoryItem> _pendingItems = [];
    private readonly List<InventoryScan> _pendingScans = [];
    private readonly List<InventoryRun> _pendingRuns = [];
    private readonly List<InventoryRemovalRefusal> _pendingRefusals = [];
    private readonly List<AuditEntry> _pendingAudit = [];
    private readonly List<(object Live, object Saved)> _loaded = [];
    private int _nextScanId = 1;
    private int _nextRunId = 1;
    private int _nextRefusalId = 1;
    private int _nextAuditId = 1;

    public List<InventoryRemovalRefusal> Refusals { get; } = [];

    public List<AuditEntry> Audit { get; } = [];

    /// <summary>Plays the IDENTITY gap a server restart leaves: the next run's id jumps by this much.</summary>
    public void SkipRunIds(int count) => _nextRunId += count;

    public void Add(InventoryRemovalRefusal refusal) => _pendingRefusals.Add(refusal);

    Task<InventoryRemovalRefusal?> IInventoryRemovalRefusalRepository.GetForUpdateAsync(int inventoryRemovalRefusalId, CancellationToken cancellationToken) =>
        Task.FromResult(Refusals.FirstOrDefault(r => r.Id == inventoryRemovalRefusalId) is { } refusal ? Track(refusal) : null);

    // By the group key, like the SQL repository.
    public Task<InventoryRemovalRefusal?> GetForUpdateByTargetAsync(InventoryRemovalGuard guard, Guid? subscriptionId, string? resourceGroup, CancellationToken cancellationToken) =>
        Task.FromResult(Refusals.FirstOrDefault(r => r.Guard == guard && r.SubscriptionId == subscriptionId
            && ResourceGroupNames.Same(r.ResourceGroup, resourceGroup)) is { } refusal ? Track(refusal) : null);

    public Task<IReadOnlyList<TResult>> ListOpenAsync<TResult>(Expression<Func<InventoryRemovalRefusal, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Refusals
            .Where(r => r.Status is InventoryRemovalRefusalStatus.Refused or InventoryRemovalRefusalStatus.Approved)
            .OrderBy(r => r.Guard).ThenBy(r => r.ResourceGroup, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.SubscriptionId).ThenBy(r => r.Id)
            .Take(InventoryScan.LatestPerGroupMaxCount + 1).AsQueryable().Select(selector)]);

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

    public Task<int> GetLatestIdAsync(CancellationToken cancellationToken) => Task.FromResult(Runs.Count == 0 ? 0 : Runs.Max(r => r.Id));

    public Task<bool> AnyBetweenAsync(int afterInventoryRunId, int beforeInventoryRunId, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.Any(r => r.Id > afterInventoryRunId && r.Id < beforeInventoryRunId));

    public List<InventoryItem> Items { get; } = [];

    public List<InventoryScan> Scans { get; } = [];

    public int Saves { get; private set; }

    public List<int> DeletedForScans { get; } = [];

    public int? FailOnSave { get; init; }

    public Exception SaveFailure { get; init; } = new TimeoutException("The database did not answer.");

    public Action? OnSaveFailure { get; init; }

    public Action? OnScanLoaded { get; init; }

    // Filter and name order as the SQL repository applies them: the group by its key, type and name case-insensitively like the collation.
    public Task<IReadOnlyList<TResult>> ListPageAsync<TResult>(InventoryItemFilter filter, InventoryScope scope, PageRequest<InventoryItemSort> page, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Filter(filter).Where(i => Sees(scope, i.SubscriptionId, i.ResourceGroup)).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id)
            .Skip(page.EffectiveStartIndex).Take(page.EffectiveCount).AsQueryable().Select(selector)]);

    public Task<int> CountAsync(InventoryItemFilter filter, InventoryScope scope, CancellationToken cancellationToken) =>
        Task.FromResult(Filter(filter).Count(i => Sees(scope, i.SubscriptionId, i.ResourceGroup)));

    /// <summary>The environments' groups and their projects, as the Environments table holds them.</summary>
    public List<(int ProjectId, InventoryGroupKey Group)> Environments { get; } = [];

    /// <summary>The members' object IDs and their projects, as the ProjectMembers table holds them.</summary>
    public List<(int ProjectId, Guid MemberObjectId)> Members { get; } = [];

    // The scope as the SQL repositories apply it, groups matched by ResourceGroupNames like the key columns.
    public bool Sees(InventoryScope scope, Guid subscriptionId, string resourceGroup) => scope.Kind switch
    {
        InventoryScopeKind.All => true,
        InventoryScopeKind.Mapped => Environments.Any(e => SameGroup(e.Group, subscriptionId, resourceGroup)),
        InventoryScopeKind.Member => Environments.Any(e => SameGroup(e.Group, subscriptionId, resourceGroup)
            && Members.Any(m => m.ProjectId == e.ProjectId && m.MemberObjectId == scope.MemberObjectId)),
        _ => false,
    };

    private static bool SameGroup(InventoryGroupKey group, Guid subscriptionId, string resourceGroup) =>
        group.SubscriptionId == subscriptionId && ResourceGroupNames.Same(group.ResourceGroup, resourceGroup);

    public Task<IReadOnlyList<InventoryGroupKey>> ListVisibleAmongAsync(InventoryScope scope, IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups.Count, InventoryScan.LatestPerGroupMaxCount);
        return Task.FromResult<IReadOnlyList<InventoryGroupKey>>([.. groups.Where(g => Sees(scope, g.SubscriptionId, g.ResourceGroup))]);
    }

    // This store keeps no project names; a project is named by its id.
    public Task<IReadOnlyList<SharedGroup>> ListSharedAmongAsync(IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups.Count, InventoryScan.LatestPerGroupMaxCount);
        return Task.FromResult<IReadOnlyList<SharedGroup>>(
        [
            .. groups
                .Select(g => (Group: g, Projects: Environments.Where(e => SameGroup(e.Group, g.SubscriptionId, g.ResourceGroup)).Select(e => e.ProjectId).Distinct().Order().ToList()))
                .Where(g => g.Projects.Count > 1)
                .Select(g => new SharedGroup(
                    g.Group,
                    [.. g.Projects.Take(SharedGroup.ListedMaxCount).Select(id => new SharingProject(id, id.ToString(System.Globalization.CultureInfo.InvariantCulture)))],
                    MoreProjects: g.Projects.Count > SharedGroup.ListedMaxCount)),
        ]);
    }

    public Exception? ListGroupsFailure { get; set; }

    // Grouped by the group key, like the SQL repository.
    public Task<IReadOnlyList<InventoryGroupKey>> ListGroupsAsync(CancellationToken cancellationToken) => ListGroupsFailure is { } failure
        ? Task.FromException<IReadOnlyList<InventoryGroupKey>>(failure)
        : Task.FromResult<IReadOnlyList<InventoryGroupKey>>([.. Environments
            .GroupBy(e => (e.Group.SubscriptionId, Key: ResourceGroupNames.KeyOf(e.Group.ResourceGroup)))
            .OrderBy(g => g.Key.Key, StringComparer.Ordinal).ThenBy(g => g.Key.SubscriptionId)
            .Take(InventoryItem.GroupsMaxCount + 1)
            .Select(g => g.First().Group)]);

    public Task<IReadOnlyList<InventoryGroupKey>> ListScannedAmongAsync(IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups.Count, InventoryScan.LatestPerGroupMaxCount);
        return Task.FromResult<IReadOnlyList<InventoryGroupKey>>([.. groups.Where(g => Scans
            .Where(s => s.Status == InventoryScanStatus.Completed && SameGroup(g, s.SubscriptionId, s.ResourceGroup))
            .MaxBy(s => s.Id)?.Kind == InventoryScanKind.Scan)]);
    }

    public Task<bool> AnyVisibleAsync(InventoryScope scope, CancellationToken cancellationToken) => Task.FromResult(scope.Kind switch
    {
        InventoryScopeKind.All or InventoryScopeKind.Mapped => Environments.Count > 0,
        InventoryScopeKind.Member => Environments.Any(e => Members.Any(m => m.ProjectId == e.ProjectId && m.MemberObjectId == scope.MemberObjectId)),
        _ => false,
    });

    Task<TResult?> IProjectEnvironmentRepository.GetVisibleAsync<TResult>(int environmentId, InventoryScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken)
        where TResult : default => throw new NotSupportedException();

    void IProjectEnvironmentRepository.Add(ProjectEnvironment environment) => throw new NotSupportedException();

    void IProjectEnvironmentRepository.Remove(ProjectEnvironment environment) => throw new NotSupportedException();

    Task<ProjectEnvironment?> IProjectEnvironmentRepository.GetForUpdateAsync(int environmentId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<ProjectEnvironment?> IProjectEnvironmentRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<int> IProjectEnvironmentRepository.CountInProjectAsync(int projectId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<IReadOnlyList<TResult>> IProjectEnvironmentRepository.ListAsync<TResult>(Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<(int Total, int NotSeen)> CountForScanAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken)
    {
        var group = Items.Where(i => i.SubscriptionId == subscriptionId && ResourceGroupNames.Same(i.ResourceGroup, resourceGroup)).ToList();
        return Task.FromResult((group.Count, group.Count(i => i.LastScanId < scanId)));
    }

    public Exception? NewestCheckFailure { get; init; }

    public Task<bool> AnySeenByScanOrLaterAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken) =>
        NewestCheckFailure is { } failure
            ? Task.FromException<bool>(failure)
            : Task.FromResult(Items.Any(i => i.SubscriptionId == subscriptionId && ResourceGroupNames.Same(i.ResourceGroup, resourceGroup) && i.LastScanId >= scanId));

    // By the group key, like the SQL repository.
    public Task<bool> AnyNewerInGroupAsync(Guid subscriptionId, string resourceGroup, int inventoryScanId, CancellationToken cancellationToken) =>
        Task.FromResult(Scans.Any(s => s.SubscriptionId == subscriptionId && ResourceGroupNames.Same(s.ResourceGroup, resourceGroup) && s.Id > inventoryScanId));

    /// <summary>Plays TRUNCATE TABLE: the scans go and the IDENTITY counter starts again at its seed.</summary>
    public void TruncateScans()
    {
        Scans.Clear();
        _nextScanId = 1;
    }

    /// <summary>Plays DBCC CHECKIDENT RESEED on a table that keeps its rows: the next scan gets <paramref name="nextScanId"/>.</summary>
    public void ReseedScans(int nextScanId) => _nextScanId = nextScanId;

    /// <summary>
    /// Plays the transaction: if the operation or the save throws, the rows deleted inside it come back, and so do the
    /// scans, runs, refusals and ledger rows as they were before it, even those an inner save already wrote; nothing it
    /// added waits for a later save.
    /// </summary>
    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        var before = Items.ToList();
        var scansBefore = Scans.Select(s => (Live: s, Saved: Snapshot(s))).ToList();
        var runsBefore = Runs.Select(r => (Live: r, Saved: Snapshot(r))).ToList();
        var refusalsBefore = Refusals.Select(r => (Live: r, Saved: Snapshot(r))).ToList();
        var auditBefore = Audit.ToList();
        var (nextScanId, nextRunId, nextRefusalId, nextAuditId) = (_nextScanId, _nextRunId, _nextRefusalId, _nextAuditId);
        try
        {
            await operation(cancellationToken);
            await SaveAsync(cancellationToken);
        }
        catch
        {
            Items.Clear();
            Items.AddRange(before);
            Restore(Scans, scansBefore);
            Restore(Runs, runsBefore);
            Restore(Refusals, refusalsBefore);
            Audit.Clear();
            Audit.AddRange(auditBefore);
            _pendingItems.Clear();
            _pendingScans.Clear();
            _pendingRuns.Clear();
            _pendingRefusals.Clear();
            _pendingAudit.Clear();
            _loaded.Clear();
            (_nextScanId, _nextRunId, _nextRefusalId, _nextAuditId) = (nextScanId, nextRunId, nextRefusalId, nextAuditId);
            throw;
        }

        static void Restore<T>(List<T> rows, List<(T Live, object Saved)> snapshot)
            where T : class
        {
            rows.Clear();
            foreach (var (live, saved) in snapshot)
            {
                CopyFields(saved, live);
                rows.Add(live);
            }
        }
    }

    /// <summary>Runs just before the rows a completed scan didn't see are deleted, with that scan's id.</summary>
    public Action<int>? BeforeDeleteNotSeen { get; set; }

    private static object Snapshot(object entity)
    {
        var copy = RuntimeHelpers.GetUninitializedObject(entity.GetType());
        CopyFields(entity, copy);
        return copy;
    }

    private IEnumerable<InventoryItem> Filter(InventoryItemFilter filter) => Items.Where(i =>
        (filter.IncludeHidden || !ResourceTypes.Of(i.Type).Hidden)
        && (filter.ResourceGroup is null || ResourceGroupNames.Same(i.ResourceGroup, filter.ResourceGroup))
        && (filter.Type is null || string.Equals(i.Type, filter.Type, StringComparison.OrdinalIgnoreCase))
        && (filter.NameContains is null || i.Name.Contains(filter.NameContains, StringComparison.OrdinalIgnoreCase)));

    public Task<IReadOnlyList<InventoryItem>> GetForUpdateByHashesAsync(IReadOnlyCollection<byte[]> resourceIdHashes, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<InventoryItem>>([.. Items.Where(i => resourceIdHashes.Any(h => h.AsSpan().SequenceEqual(i.ResourceIdHash))).Select(Track)]);

    public void Add(InventoryItem item) => _pendingItems.Add(item);

    public Task<IReadOnlyList<byte[]>> ListNotSeenHashesAsync(Guid subscriptionId, string resourceGroup, int scanId, int maxCount, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<byte[]>>([.. Items
            .Where(i => i.SubscriptionId == subscriptionId && ResourceGroupNames.Same(i.ResourceGroup, resourceGroup) && i.LastScanId < scanId)
            .Select(i => i.ResourceIdHash)
            .Order(Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b)))
            .Take(maxCount)]);

    public Task<int> DeleteNotSeenAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken)
    {
        DeletedForScans.Add(scanId);
        BeforeDeleteNotSeen?.Invoke(scanId);
        var removed = Items.RemoveAll(i => i.SubscriptionId == subscriptionId && ResourceGroupNames.Same(i.ResourceGroup, resourceGroup) && i.LastScanId < scanId);
        return Task.FromResult(removed);
    }

    // Grouped by the group key, like the SQL repository.
    public Task<IReadOnlyList<InventoryGroupCount>> CountPerGroupAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<InventoryGroupCount>>([.. Items
            .GroupBy(i => (i.SubscriptionId, ResourceGroup: ResourceGroupNames.KeyOf(i.ResourceGroup)))
            .Select(g => new InventoryGroupCount(g.Key.SubscriptionId, g.First().ResourceGroup, g.Count()))
            .OrderBy(g => g.ResourceGroup, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.SubscriptionId)
            .Take(InventoryItem.GroupsMaxCount)]);

    public Task<IReadOnlyList<string>> ListTypesAsync(InventoryScope scope, bool includeHidden, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([.. Items.Where(i => Sees(scope, i.SubscriptionId, i.ResourceGroup) && (includeHidden || !ResourceTypes.Of(i.Type).Hidden))
            .Select(i => i.Type).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).Take(InventoryItem.TypesMaxCount)]);

    public Task<int> DeleteGroupAsync(Guid subscriptionId, string resourceGroup, CancellationToken cancellationToken) =>
        Task.FromResult(Items.RemoveAll(i => i.SubscriptionId == subscriptionId && ResourceGroupNames.Same(i.ResourceGroup, resourceGroup)));

    public void Add(InventoryScan scan) => _pendingScans.Add(scan);

    public Task<InventoryScan?> GetForUpdateAsync(int inventoryScanId, CancellationToken cancellationToken)
    {
        OnScanLoaded?.Invoke();
        var scan = Scans.FirstOrDefault(s => s.Id == inventoryScanId);
        return Task.FromResult(scan is null ? null : Track(scan));
    }

    public Task<TResult?> GetLatestAsync<TResult>(InventoryScope scope, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Scans.Where(s => s.Kind == InventoryScanKind.Scan && Sees(scope, s.SubscriptionId, s.ResourceGroup)).AsQueryable().OrderByDescending(s => s.Id).Select(selector).FirstOrDefault());

    public Task<IReadOnlyList<TResult>> ListLatestFailedPerGroupAsync<TResult>(InventoryScope scope, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken) =>
        LatestPerGroup(s => s.Status == InventoryScanStatus.Failed && Sees(scope, s.SubscriptionId, s.ResourceGroup), selector);

    public Task<IReadOnlyList<TResult>> ListLatestNotCompletedPerGroupAsync<TResult>(int afterInventoryScanId, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Latest().Where(s => s.Status != InventoryScanStatus.Completed && s.Id > afterInventoryScanId)
            .OrderBy(s => s.Id).Take(InventoryScan.LatestPerGroupMaxCount).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<TResult>> ListLatestRemovalRunAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        var runAt = Scans.Where(s => s.Kind == InventoryScanKind.Removal && s.ItemsRemoved > 0).MaxBy(s => s.Id)?.StartedAtUtc;
        return LatestPerGroup(s => s.Kind == InventoryScanKind.Removal && s.ItemsRemoved > 0 && s.StartedAtUtc == runAt, selector);
    }

    public Task<IReadOnlyList<TResult>> ListRemovalsInRunAsync<TResult>(int inventoryRunId, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Scans.Where(s => s.InventoryRunId == inventoryRunId && s.Kind == InventoryScanKind.Removal)
            .OrderBy(s => s.Id).Take(InventoryItem.GroupsMaxCount).AsQueryable().Select(selector)]);

    public List<InventoryRun> Runs { get; } = [];

    /// <summary>Runs once, after the first of the page's two kinds of read: what a job does between the page's reads.</summary>
    public Func<Task>? BetweenReads { get; set; }

    public async Task<IReadOnlyList<TResult>> ListLatestInGroupsAsync<TResult>(IReadOnlyCollection<InventoryGroupKey> groups, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups.Count, InventoryScan.LatestPerGroupMaxCount);
        IReadOnlyList<TResult> found = [.. Scans
            .Where(s => groups.Any(g => g.SubscriptionId == s.SubscriptionId && ResourceGroupNames.Same(g.ResourceGroup, s.ResourceGroup)))
            .GroupBy(s => (s.SubscriptionId, ResourceGroup: ResourceGroupNames.KeyOf(s.ResourceGroup)))
            .Select(g => g.MaxBy(s => s.Id)!)
            .OrderBy(s => s.ResourceGroup, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.SubscriptionId).ThenBy(s => s.Id)
            .AsQueryable().Select(selector)];
        await RunBetweenReadsAsync();
        return found;
    }

    public void Add(InventoryRun run) => _pendingRuns.Add(run);

    Task<InventoryRun?> IInventoryRunRepository.GetForUpdateAsync(int inventoryRunId, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.Id == inventoryRunId) is { } run ? Track(run) : null);

    public Task<InventoryRun?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.CreationKey == creationKey) is { } run ? Track(run) : null);

    public async Task<TResult?> GetLatestFinishedAsync<TResult>(Expression<Func<InventoryRun, TResult>> selector, CancellationToken cancellationToken)
    {
        var found = Runs.Where(r => r.FinishedAtUtc is not null).OrderByDescending(r => r.Id).AsQueryable().Select(selector).FirstOrDefault();
        await RunBetweenReadsAsync();
        return found;
    }

    public int ExpiredDeletes { get; private set; }

    public Exception? ExpiredDeleteFailure { get; init; }

    public Task<int> DeleteExpiredAsync(DateTimeOffset startedBeforeUtc, int? latestFinishedRunId, int maxCount, CancellationToken cancellationToken)
    {
        ExpiredDeletes++;
        if (ExpiredDeleteFailure is { } failure)
        {
            return Task.FromException<int>(failure);
        }

        var newestPerGroup = Latest().Select(s => s.Id).ToHashSet();
        var newestRemoval = Scans.Where(s => s.Kind == InventoryScanKind.Removal && s.ItemsRemoved > 0).MaxBy(s => s.Id)?.Id;
        var newestScan = Scans.Where(s => s.Kind == InventoryScanKind.Scan).OrderByDescending(s => s.StartedAtUtc).ThenByDescending(s => s.Id).FirstOrDefault()?.Id;
        var referenced = Items.Select(i => i.LastScanId).ToHashSet();
        var expired = Scans
            .Where(s => s.StartedAtUtc < startedBeforeUtc
                && (s.InventoryRunId is not { } runId || (latestFinishedRunId is { } latest && runId < latest))
                && !newestPerGroup.Contains(s.Id) && s.Id != newestRemoval && s.Id != newestScan && !referenced.Contains(s.Id))
            .OrderBy(s => s.Id).Take(maxCount).Select(s => s.Id).ToHashSet();
        return Task.FromResult(Scans.RemoveAll(s => expired.Contains(s.Id)));
    }

    Task<int> IInventoryRunRepository.DeleteExpiredAsync(DateTimeOffset finishedBeforeUtc, int latestFinishedRunId, int maxCount, CancellationToken cancellationToken)
    {
        ExpiredDeletes++;
        var expired = Runs
            .Where(r => r.Id < latestFinishedRunId && r.FinishedAtUtc < finishedBeforeUtc && !Scans.Any(s => s.InventoryRunId == r.Id))
            .OrderBy(r => r.Id).Take(maxCount).Select(r => r.Id).ToHashSet();
        return Task.FromResult(Runs.RemoveAll(r => expired.Contains(r.Id)));
    }

    private async Task RunBetweenReadsAsync()
    {
        if (BetweenReads is { } action)
        {
            BetweenReads = null;
            await action();
        }
    }

    // Grouped by the group key, like the SQL repository.
    private IEnumerable<InventoryScan> Latest() => Scans.GroupBy(s => (s.SubscriptionId, ResourceGroup: ResourceGroupNames.KeyOf(s.ResourceGroup))).Select(g => g.MaxBy(s => s.Id)!);

    // OrdinalIgnoreCase differs from the SQL collation around punctuation (SQL puts "rg-b" after "rga", this puts it
    // before), so no test may rely on the order of names that differ there.
    private Task<IReadOnlyList<TResult>> LatestPerGroup<TResult>(Func<InventoryScan, bool> filter, Expression<Func<InventoryScan, TResult>> selector) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Latest().Where(filter)
            .OrderBy(s => s.ResourceGroup, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.SubscriptionId).ThenBy(s => s.Id)
            .Take(InventoryScan.LatestPerGroupMaxCount + 1).AsQueryable().Select(selector)]);

    public Task SaveAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Saves++;
        if (FailOnSave == Saves)
        {
            // Plays the failed save's scope being disposed: what it added is dropped, and what it loaded goes back to the
            // last successful save (restored oldest last, so an entity loaded twice ends at its first snapshot).
            _pendingScans.Clear();
            _pendingItems.Clear();
            _pendingRuns.Clear();
            _pendingRefusals.Clear();
            _pendingAudit.Clear();
            for (var i = _loaded.Count - 1; i >= 0; i--)
            {
                CopyFields(_loaded[i].Saved, _loaded[i].Live);
            }

            _loaded.Clear();
            OnSaveFailure?.Invoke();
            throw SaveFailure;
        }

        _loaded.Clear();

        foreach (var scan in _pendingScans)
        {
            // Plays the IDENTITY column: the key exists only after the save.
            typeof(InventoryScan).GetProperty(nameof(InventoryScan.Id))!.SetValue(scan, _nextScanId++);
            Scans.Add(scan);
        }

        foreach (var run in _pendingRuns)
        {
            typeof(InventoryRun).GetProperty(nameof(InventoryRun.Id))!.SetValue(run, _nextRunId++);
            Runs.Add(run);
        }

        foreach (var refusal in _pendingRefusals)
        {
            typeof(InventoryRemovalRefusal).GetProperty(nameof(InventoryRemovalRefusal.Id))!.SetValue(refusal, _nextRefusalId++);
            Refusals.Add(refusal);
        }

        foreach (var entry in _pendingAudit)
        {
            typeof(AuditEntry).GetProperty(nameof(AuditEntry.Id))!.SetValue(entry, _nextAuditId++);
            Audit.Add(entry);
        }

        Items.AddRange(_pendingItems);
        _pendingScans.Clear();
        _pendingItems.Clear();
        _pendingRuns.Clear();
        _pendingRefusals.Clear();
        _pendingAudit.Clear();
        return Task.CompletedTask;
    }

    private T Track<T>(T entity)
        where T : class
    {
        var saved = RuntimeHelpers.GetUninitializedObject(typeof(T));
        CopyFields(entity, saved);
        _loaded.Add((entity, saved));
        return entity;
    }

    private static void CopyFields(object from, object to)
    {
        foreach (var field in from.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            field.SetValue(to, field.GetValue(from));
        }
    }
}

internal sealed class FakeInventoryReader(IReadOnlyList<IReadOnlyList<InventoryResource>> pages) : IInventoryReader
{
    public int? FailOnPage { get; init; }

    public Exception Failure { get; init; } = new InvalidOperationException("Resource Graph throttled the request.");

    public Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken)
    {
        var index = continuationToken is null ? 0 : int.Parse(continuationToken, System.Globalization.CultureInfo.InvariantCulture);
        if (FailOnPage == index)
        {
            throw Failure;
        }

        var next = index + 1 < pages.Count ? (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        return Task.FromResult(new InventoryPage(pages[index], next, pages.Sum(p => p.Count)));
    }
}

// One page of ResourceCounts[group] sites per resource group, named after the group; a group nobody listed reads as
// empty, as Resource Graph answers for a group that doesn't exist.
internal sealed record FakeGroupsInventoryReader(IReadOnlyDictionary<string, int> ResourceCounts) : IInventoryReader
{
    public IReadOnlySet<string> Failing { get; init; } = new HashSet<string>();

    public Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken)
    {
        if (Failing.Contains(scope.ResourceGroupName))
        {
            throw new InvalidOperationException("Resource Graph throttled the request.");
        }

        var count = ResourceCounts.TryGetValue(scope.ResourceGroupName, out var found) ? found : 0;
        IReadOnlyList<InventoryResource> resources = [.. Enumerable.Range(0, count).Select(n => new InventoryResource(
            $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}/providers/Microsoft.Web/sites/site-{n}",
            $"{scope.ResourceGroupName.ToLowerInvariant()}-{n}",
            "Microsoft.Web/sites",
            "westeurope",
            new Dictionary<string, string>()))];
        return Task.FromResult(new InventoryPage(resources, null, resources.Count));
    }
}

internal sealed class FakeOperationRunner(params object[] services) : IBackgroundOperationRunner
{
    public Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
        where TService : notnull => operation(services.OfType<TService>().Single(), cancellationToken);

    public Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
        where TService : notnull => operation(services.OfType<TService>().Single(), cancellationToken);
}

internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, IReadOnlyList<KeyValuePair<string, object?>> State, Exception? Exception)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, state as IReadOnlyList<KeyValuePair<string, object?>> ?? [], exception));
}

// The lease rows as SQL keeps them: taking and extending act at once, like the repository's single UPDATE statements.
internal sealed class FakeJobLeaseStore : IJobLeaseRepository, IUnitOfWork
{
    private readonly Lock _lock = new();
    private readonly List<JobLease> _pending = [];
    private readonly Dictionary<string, (Guid OwnerId, DateTimeOffset ExpiresAtUtc)> _rows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Thrown by every extension (renewal or release) while set.</summary>
    public Exception? ExtendFailure { get; set; }

    /// <summary>Plays a commit that succeeded but whose answer was lost: the row is written, then the retry reports a duplicate.</summary>
    public bool ReportDuplicateAfterCommit { get; init; }

    public int Extensions { get; private set; }

    public (Guid OwnerId, DateTimeOffset ExpiresAtUtc)? Row(string name)
    {
        lock (_lock)
        {
            return _rows.TryGetValue(name, out var row) ? row : null;
        }
    }

    /// <summary>Plays another process taking the lease.</summary>
    public void TakeOver(string name)
    {
        lock (_lock)
        {
            _rows[name] = (Guid.NewGuid(), _rows[name].ExpiresAtUtc);
        }
    }

    /// <summary>Plays another process holding the lease until <paramref name="expiresAtUtc"/>, or renewing it.</summary>
    public void Hold(string name, Guid ownerId, DateTimeOffset expiresAtUtc)
    {
        lock (_lock)
        {
            _rows[name] = (ownerId, expiresAtUtc);
        }
    }

    public void Add(JobLease lease)
    {
        lock (_lock)
        {
            _pending.Add(lease);
        }
    }

    public Task<DateTimeOffset?> GetExpiryAsync(string name, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(_rows.TryGetValue(name, out var row) ? row.ExpiresAtUtc : (DateTimeOffset?)null);
        }
    }

    public Task<bool> TryTakeAsync(string name, Guid ownerId, DateTimeOffset nowUtc, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (!_rows.TryGetValue(name, out var row) || (row.ExpiresAtUtc > nowUtc && row.OwnerId != ownerId))
            {
                return Task.FromResult(false);
            }

            _rows[name] = (ownerId, expiresAtUtc);
            return Task.FromResult(true);
        }
    }

    public Task<bool> TryExtendAsync(string name, Guid ownerId, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Extensions++;
            if (ExtendFailure is { } failure)
            {
                return Task.FromException<bool>(failure);
            }

            if (!_rows.TryGetValue(name, out var row) || row.OwnerId != ownerId)
            {
                return Task.FromResult(false);
            }

            _rows[name] = (ownerId, expiresAtUtc);
            return Task.FromResult(true);
        }
    }

    public Task SaveAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            var pending = _pending.ToList();
            _pending.Clear();
            foreach (var lease in pending)
            {
                if (_rows.ContainsKey(lease.Name))
                {
                    throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
                }

                _rows[lease.Name] = (lease.OwnerId, lease.ExpiresAtUtc);
                if (ReportDuplicateAfterCommit)
                {
                    throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
                }
            }

            return Task.CompletedTask;
        }
    }

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        await operation(cancellationToken);
        await SaveAsync(cancellationToken);
    }
}

internal static class TestLeases
{
    public static JobLeaseTiming Timing { get; } = new(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));

    public static JobLeases For(TimeProvider time, FakeJobLeaseStore? store = null)
    {
        store ??= new FakeJobLeaseStore();
        return new JobLeases(store, store, time);
    }
}
