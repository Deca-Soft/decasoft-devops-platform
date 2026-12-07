using System.Collections.Concurrent;
using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

// The page's reads, and an Admin's approval of a refused removal; the web tests never scan, so the job's writes are refused.
internal sealed class InMemoryInventory : IInventoryItemRepository, IInventoryScanRepository, IInventoryRunRepository, IInventoryRemovalRefusalRepository, IAuditEntryRepository
{
    private readonly List<InventoryItem> _items = [];
    private readonly List<InventoryScan> _scans = [];
    private readonly List<InventoryRun> _runs = [];
    private readonly List<InventoryRemovalRefusal> _refusals = [];
    private readonly List<AuditEntry> _audit = [];

    public int Reads { get; private set; }

    private readonly ConcurrentQueue<(InventoryItemFilter Filter, PageRequest<InventoryItemSort> Page)> _pageRequests = new();

    /// <summary>Every page the grid asked for, in order, with its filter: what the UI sent to the server.</summary>
    public IReadOnlyList<(InventoryItemFilter Filter, PageRequest<InventoryItemSort> Page)> PageRequests => [.. _pageRequests];

    public static readonly Guid Subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    public const string DefaultGroup = "rg-test";

    /// <summary>Who sees what: the reads apply the visible scope against these, as the SQL repositories do.</summary>
    public InMemoryProjects Projects { get; } = new();

    public InMemoryInventory WithResource(string name, string type = "Microsoft.Web/sites", string resourceGroup = DefaultGroup)
    {
        _items.Add(InventoryItem.Create(
            $"/subscriptions/{Subscription:D}/resourceGroups/{resourceGroup}/providers/{type}/{name}",
            Subscription,
            resourceGroup,
            name,
            type,
            "westeurope",
            "{}",
            scanId: 1,
            DateTimeOffset.Parse("2026-12-05T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
        return this;
    }

    public InMemoryInventory WithProject(string key, string[] resourceGroups, params Guid[] members)
    {
        ArgumentNullException.ThrowIfNull(resourceGroups);
        var project = Projects.Seed(key, [.. resourceGroups.Select(g => new InventoryGroupKey(Subscription, g))]);
        foreach (var member in members)
        {
            Projects.AddMember(project, member);
        }

        return this;
    }

    public void ReplaceRepositories(IServiceCollection services)
    {
        Projects.ReplaceRepositories(services);
        services.RemoveAll<IInventoryItemRepository>();
        services.RemoveAll<IInventoryScanRepository>();
        services.RemoveAll<IInventoryRunRepository>();
        services.RemoveAll<IInventoryRemovalRefusalRepository>();
        services.RemoveAll<IAuditEntryRepository>();
        services.AddSingleton<IInventoryItemRepository>(this);
        services.AddSingleton<IInventoryScanRepository>(this);
        services.AddSingleton<IInventoryRunRepository>(this);
        services.AddSingleton<IInventoryRemovalRefusalRepository>(this);
        services.AddSingleton<IAuditEntryRepository>(this);
    }

    public Exception? ListFailure { get; set; }

    public Task<IReadOnlyList<TResult>> ListPageAsync<TResult>(InventoryItemFilter filter, InventoryScope scope, PageRequest<InventoryItemSort> page, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        Reads++;
        _pageRequests.Enqueue((filter, page));
        if (ListFailure is { } failure)
        {
            throw failure;
        }

        return Task.FromResult<IReadOnlyList<TResult>>([.. Visible(filter, scope).OrderBy(i => i.Name, StringComparer.Ordinal)
            .Skip(page.EffectiveStartIndex).Take(page.EffectiveCount).AsQueryable().Select(selector)]);
    }

    /// <summary>Runs inside the first count, after that operation's session check: the next operation sees its effect.</summary>
    public Func<Task>? DuringFirstCount { get; set; }

    public async Task<int> CountAsync(InventoryItemFilter filter, InventoryScope scope, CancellationToken cancellationToken)
    {
        Reads++;
        if (DuringFirstCount is { } action)
        {
            DuringFirstCount = null;
            await action();
        }

        return Visible(filter, scope).Count();
    }
    // The filter as the SQL repository applies it: the group by its key, type and name case-insensitively like the collation.
    private IEnumerable<InventoryItem> Visible(InventoryItemFilter filter, InventoryScope scope) =>
        _items.Where(i => Projects.Sees(scope, i.SubscriptionId, i.ResourceGroup)
            && (filter.IncludeHidden || !ResourceTypes.Of(i.Type).Hidden)
            && (filter.ResourceGroup is null || ResourceGroupNames.Same(i.ResourceGroup, filter.ResourceGroup))
            && (filter.Type is null || string.Equals(i.Type, filter.Type, StringComparison.OrdinalIgnoreCase))
            && (filter.NameContains is null || i.Name.Contains(filter.NameContains, StringComparison.OrdinalIgnoreCase)));

    public InMemoryInventory WithScan(InventoryScan scan)
    {
        _scans.Add(scan);
        return this;
    }

    /// <summary>Gets the next run id, as the IDENTITY column would.</summary>
    public InMemoryInventory WithRun(InventoryRun run)
    {
        typeof(InventoryRun).GetProperty(nameof(InventoryRun.Id))!.SetValue(run, _runs.Count + 1);
        _runs.Add(run);
        return this;
    }

    // As the SQL repository answers, with the list's order standing in for the IDENTITY order.
    public Task<TResult?> GetLatestAsync<TResult>(InventoryScope scope, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(_scans.Where(s => s.Kind == InventoryScanKind.Scan && Projects.Sees(scope, s.SubscriptionId, s.ResourceGroup))
            .AsQueryable().Select(selector).LastOrDefault());
    }

    public Task<IReadOnlyList<TResult>> ListLatestFailedPerGroupAsync<TResult>(InventoryScope scope, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken) =>
        LatestPerGroup(s => s.Status == InventoryScanStatus.Failed && Projects.Sees(scope, s.SubscriptionId, s.ResourceGroup), selector);

    public Task<IReadOnlyList<TResult>> ListLatestNotCompletedPerGroupAsync<TResult>(int afterInventoryScanId, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListLatestRemovalRunAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        var runAt = _scans.LastOrDefault(s => s.Kind == InventoryScanKind.Removal && s.ItemsRemoved > 0)?.StartedAtUtc;
        return LatestPerGroup(s => s.Kind == InventoryScanKind.Removal && s.ItemsRemoved > 0 && s.StartedAtUtc == runAt, selector);
    }

    public Task<IReadOnlyList<TResult>> ListRemovalsInRunAsync<TResult>(int inventoryRunId, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListLatestInGroupsAsync<TResult>(IReadOnlyCollection<InventoryGroupKey> groups, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<TResult>>([.. _scans
            .Where(s => groups.Any(g => g.SubscriptionId == s.SubscriptionId && ResourceGroupNames.Same(g.ResourceGroup, s.ResourceGroup)))
            .GroupBy(s => (s.SubscriptionId, ResourceGroupNames.KeyOf(s.ResourceGroup)))
            .Select(g => g.Last())
            .AsQueryable().Select(selector)]);
    }

    public Task<IReadOnlyList<InventoryGroupKey>> ListScannedAmongAsync(IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<InventoryGroupKey>>([.. groups.Where(g => _scans
            .LastOrDefault(s => s.Status == InventoryScanStatus.Completed && g.SubscriptionId == s.SubscriptionId && ResourceGroupNames.Same(g.ResourceGroup, s.ResourceGroup))
            ?.Kind == InventoryScanKind.Scan)]);
    }

    public Task<TResult?> GetLatestFinishedAsync<TResult>(Expression<Func<InventoryRun, TResult>> selector, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(_runs.Where(r => r.FinishedAtUtc is not null).AsQueryable().Select(selector).LastOrDefault());
    }

    /// <summary>Thrown by the newest run id's read, which Scan now's baseline and every progress check make.</summary>
    public Exception? LatestRunIdFailure { get; set; }

    public Task<int> GetLatestIdAsync(CancellationToken cancellationToken)
    {
        Reads++;
        return LatestRunIdFailure is { } failure ? Task.FromException<int>(failure) : Task.FromResult(_runs.Count);
    }

    public Task<bool> AnyBetweenAsync(int afterInventoryRunId, int beforeInventoryRunId, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>Gets the next id, as the IDENTITY column would.</summary>
    public InMemoryInventory WithRefusal(InventoryRemovalRefusal refusal)
    {
        typeof(InventoryRemovalRefusal).GetProperty(nameof(InventoryRemovalRefusal.Id))!.SetValue(refusal, _refusals.Count + 1);
        _refusals.Add(refusal);
        return this;
    }

    public IReadOnlyList<InventoryRemovalRefusal> Refusals => _refusals;

    /// <summary>An Admin's approval is the one write a page makes here.</summary>
    public IReadOnlyList<AuditEntry> Audit => _audit;

    public void Add(InventoryRemovalRefusal refusal) => throw new NotSupportedException();

    Task<InventoryRemovalRefusal?> IInventoryRemovalRefusalRepository.GetForUpdateAsync(int inventoryRemovalRefusalId, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(_refusals.FirstOrDefault(r => r.Id == inventoryRemovalRefusalId));
    }

    public Task<InventoryRemovalRefusal?> GetForUpdateByTargetAsync(InventoryRemovalGuard guard, Guid? subscriptionId, string? resourceGroup, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListOpenAsync<TResult>(Expression<Func<InventoryRemovalRefusal, TResult>> selector, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<TResult>>([.. _refusals
            .Where(r => r.Status is InventoryRemovalRefusalStatus.Refused or InventoryRemovalRefusalStatus.Approved)
            .AsQueryable().Select(selector)]);
    }

    public void Add(AuditEntry entry)
    {
        Reads++;
        // As IDENTITY on insert: a notification names its audit entry by this id.
        typeof(AuditEntry).GetProperty(nameof(AuditEntry.Id))!.SetValue(entry, _audit.Count + 1);
        _audit.Add(entry);
    }

    public Task<bool> ExistsAsync(Guid creationKey, CancellationToken cancellationToken) =>
        Task.FromResult(_audit.Any(a => a.CreationKey == creationKey));

    public Task<TResult?> GetByCreationKeyAsync<TResult>(Guid creationKey, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(_audit.Where(a => a.CreationKey == creationKey).AsQueryable().Select(selector).FirstOrDefault());

    public Task<IReadOnlyList<TResult>> ListRequestEntriesAmongAsync<TResult>(IReadOnlyCollection<int> auditEntryIds, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. _audit.Where(a => auditEntryIds.Contains(a.Id) && a.ChangeRequestId != null).OrderBy(a => a.Id)
            .Take(AuditEntry.RequestHistoryMaxCount).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<TResult>> ListLatestForChangeRequestAsync<TResult>(int changeRequestId, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Enumerable.Reverse(_audit).Where(a => a.ChangeRequestId == changeRequestId).Take(AuditEntry.RequestHistoryMaxCount + 1).AsQueryable().Select(selector)]);

    /// <summary>
    /// For the approval's transaction: runs the operation with no database, as the sign-in's save already does with nothing
    /// tracked. Changes made to these lists are kept, as a commit would.
    /// </summary>
    public static void ReplaceUnitOfWork(IServiceCollection services)
    {
        services.RemoveAll<IUnitOfWork>();
        services.AddSingleton<IUnitOfWork>(new ImmediateUnitOfWork());
    }

    private sealed class ImmediateUnitOfWork : IUnitOfWork
    {
        public Task SaveAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) => operation(cancellationToken);
    }

    public void Add(InventoryRun run) => throw new NotSupportedException();

    Task<InventoryRun?> IInventoryRunRepository.GetForUpdateAsync(int inventoryRunId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<InventoryRun?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    Task<int> IInventoryRunRepository.DeleteExpiredAsync(DateTimeOffset finishedBeforeUtc, int latestFinishedRunId, int maxCount, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<int> DeleteExpiredAsync(DateTimeOffset startedBeforeUtc, int? latestFinishedRunId, int maxCount, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
    // Grouped by the group key, like the SQL repository.
    private IEnumerable<InventoryScan> Latest() => _scans.GroupBy(s => (s.SubscriptionId, ResourceGroupNames.KeyOf(s.ResourceGroup))).Select(g => g.Last());

    // OrdinalIgnoreCase differs from the SQL collation around punctuation (SQL puts "rg-b" after "rga", this puts it
    // before), so no test may rely on the order of names that differ there.
    private Task<IReadOnlyList<TResult>> LatestPerGroup<TResult>(Func<InventoryScan, bool> filter, Expression<Func<InventoryScan, TResult>> selector)
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<TResult>>([.. Latest().Where(filter)
            .OrderBy(s => s.ResourceGroup, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.SubscriptionId)
            .Take(InventoryScan.LatestPerGroupMaxCount + 1).AsQueryable().Select(selector)]);
    }

    public Task<IReadOnlyList<InventoryItem>> GetForUpdateByHashesAsync(IReadOnlyCollection<byte[]> resourceIdHashes, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Add(InventoryItem item) => throw new NotSupportedException();

    public Task<(int Total, int NotSeen)> CountForScanAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> AnySeenByScanOrLaterAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<byte[]>> ListNotSeenHashesAsync(Guid subscriptionId, string resourceGroup, int scanId, int maxCount, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<int> DeleteNotSeenAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<InventoryGroupCount>> CountPerGroupAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>Runs inside the next type list read, before it answers: what the page does meanwhile happens first.</summary>
    public Func<Task>? DuringNextTypeList { get; set; }

    public async Task<IReadOnlyList<string>> ListTypesAsync(InventoryScope scope, bool includeHidden, CancellationToken cancellationToken)
    {
        Reads++;
        IReadOnlyList<string> types = [.. Visible(new InventoryItemFilter(IncludeHidden: includeHidden), scope).Select(i => i.Type).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).Take(InventoryItem.TypesMaxCount)];
        if (DuringNextTypeList is { } action)
        {
            DuringNextTypeList = null;
            await action();
        }

        return types;
    }

    public Task<int> DeleteGroupAsync(Guid subscriptionId, string resourceGroup, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Add(InventoryScan scan) => throw new NotSupportedException();

    public Task<InventoryScan?> GetForUpdateAsync(int inventoryScanId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> AnyNewerInGroupAsync(Guid subscriptionId, string resourceGroup, int inventoryScanId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
