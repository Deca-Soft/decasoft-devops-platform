using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

// The page's reads only; the web tests never scan, so the writes are refused.
internal sealed class InMemoryInventory : IInventoryItemRepository, IInventoryScanRepository, IInventoryRunRepository, IInventoryRemovalRefusalRepository, IAuditEntryRepository
{
    private readonly List<InventoryItem> _items = [];
    private readonly List<InventoryScan> _scans = [];
    private readonly List<InventoryRun> _runs = [];

    public int Reads { get; private set; }

    public InMemoryInventory WithResource(string name)
    {
        _items.Add(InventoryItem.Create(
            $"/subscriptions/00000000-0000-0000-0000-0000000000a1/resourceGroups/rg-test/providers/Microsoft.Web/sites/{name}",
            Guid.Parse("00000000-0000-0000-0000-0000000000a1"),
            "rg-test",
            name,
            "Microsoft.Web/sites",
            "westeurope",
            "{}",
            scanId: 1,
            DateTimeOffset.Parse("2026-12-05T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
        return this;
    }

    public void ReplaceRepositories(IServiceCollection services)
    {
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

    public Task<IReadOnlyList<TResult>> ListPageAsync<TResult>(InventoryItemFilter filter, PageRequest<InventoryItemSort> page, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        Reads++;
        if (ListFailure is { } failure)
        {
            throw failure;
        }

        return Task.FromResult<IReadOnlyList<TResult>>([.. _items.OrderBy(i => i.Name, StringComparer.Ordinal)
            .Skip(page.EffectiveStartIndex).Take(page.EffectiveCount).AsQueryable().Select(selector)]);
    }

    /// <summary>Runs inside the first count, after that operation's session check: the next operation sees its effect.</summary>
    public Func<Task>? DuringFirstCount { get; set; }

    public async Task<int> CountAsync(InventoryItemFilter filter, CancellationToken cancellationToken)
    {
        Reads++;
        if (DuringFirstCount is { } action)
        {
            DuringFirstCount = null;
            await action();
        }

        return _items.Count;
    }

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
    public Task<TResult?> GetLatestAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(_scans.Where(s => s.Kind == InventoryScanKind.Scan).AsQueryable().Select(selector).LastOrDefault());
    }

    public Task<IReadOnlyList<TResult>> ListLatestFailedPerGroupAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken) =>
        LatestPerGroup(s => s.Status == InventoryScanStatus.Failed, selector);

    public Task<IReadOnlyList<TResult>> ListLatestNotCompletedPerGroupAsync<TResult>(int afterInventoryScanId, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListLatestRemovalRunAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        var runAt = _scans.LastOrDefault(s => s.Kind == InventoryScanKind.Removal && s.ItemsRemoved > 0)?.StartedAtUtc;
        return LatestPerGroup(s => s.Kind == InventoryScanKind.Removal && s.ItemsRemoved > 0 && s.StartedAtUtc == runAt, selector);
    }

    public Task<IReadOnlyList<TResult>> ListLatestInGroupsAsync<TResult>(IReadOnlyCollection<InventoryGroupKey> groups, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<TResult>>([.. _scans
            .Where(s => groups.Any(g => g.SubscriptionId == s.SubscriptionId && string.Equals(g.ResourceGroup, s.ResourceGroup, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(s => (s.SubscriptionId, s.ResourceGroup.ToUpperInvariant()))
            .Select(g => g.Last())
            .AsQueryable().Select(selector)]);
    }

    public Task<TResult?> GetLatestFinishedAsync<TResult>(Expression<Func<InventoryRun, TResult>> selector, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(_runs.Where(r => r.FinishedAtUtc is not null).AsQueryable().Select(selector).LastOrDefault());
    }

    public Task<int> GetLatestIdAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> AnyBetweenAsync(int afterInventoryRunId, int beforeInventoryRunId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Add(InventoryRemovalRefusal refusal) => throw new NotSupportedException();

    Task<InventoryRemovalRefusal?> IInventoryRemovalRefusalRepository.GetForUpdateAsync(int inventoryRemovalRefusalId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<InventoryRemovalRefusal?> GetForUpdateByTargetAsync(InventoryRemovalGuard guard, Guid? subscriptionId, string? resourceGroup, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListOpenAsync<TResult>(Expression<Func<InventoryRemovalRefusal, TResult>> selector, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<TResult>>([]);
    }

    public void Add(AuditEntry entry)
    {
        Reads++;
        throw new NotSupportedException();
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

    // Grouped case-insensitively, like the database collation.
    private IEnumerable<InventoryScan> Latest() => _scans.GroupBy(s => (s.SubscriptionId, s.ResourceGroup.ToUpperInvariant())).Select(g => g.Last());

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

    public Task<int> DeleteNotSeenAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<InventoryGroupCount>> CountPerGroupAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<int> DeleteGroupAsync(Guid subscriptionId, string resourceGroup, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Add(InventoryScan scan) => throw new NotSupportedException();

    public Task<InventoryScan?> GetForUpdateAsync(int inventoryScanId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> AnyNewerInGroupAsync(Guid subscriptionId, string resourceGroup, int inventoryScanId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
