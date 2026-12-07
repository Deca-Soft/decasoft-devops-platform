using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Projects;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Inventory;

internal sealed class InventoryItemRepository(PlatformDbContext db) : IInventoryItemRepository
{
    public async Task<IReadOnlyList<TResult>> ListPageAsync<TResult>(
        InventoryItemFilter filter,
        InventoryScope scope,
        PageRequest<InventoryItemSort> page,
        Expression<Func<InventoryItem, TResult>> selector,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);

        return await Order(Filter(filter).Visible(db, scope), page.Sort, page.Descending)
            .Skip(page.EffectiveStartIndex)
            .Take(page.EffectiveCount)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<int> CountAsync(InventoryItemFilter filter, InventoryScope scope, CancellationToken cancellationToken) =>
        Filter(filter).Visible(db, scope).CountAsync(cancellationToken);

    public async Task<IReadOnlyList<InventoryItem>> GetForUpdateByHashesAsync(IReadOnlyCollection<byte[]> resourceIdHashes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resourceIdHashes);
        if (resourceIdHashes.Count == 0)
        {
            return [];
        }

        // Callers send at most one batch (500): one IN list, well under SQL Server's parameter limit.
        return await db.Set<InventoryItem>().AsTracking()
            .Where(i => resourceIdHashes.Contains(i.ResourceIdHash))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public void Add(InventoryItem item) => db.Set<InventoryItem>().Add(item);

    public async Task<(int Total, int NotSeen)> CountForScanAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken)
    {
        // One query: GROUP BY a constant gives both counts in a single row (none when the group has no rows).
        var counts = await db.Set<InventoryItem>()
            .Where(i => i.SubscriptionId == subscriptionId && i.ResourceGroupKey == ResourceGroupNames.KeyOf(resourceGroup))
            .GroupBy(_ => 1)
            .Select(g => new { Total = g.Count(), NotSeen = g.Count(i => i.LastScanId < scanId) })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return counts is null ? (0, 0) : (counts.Total, counts.NotSeen);
    }

    public Task<bool> AnySeenByScanOrLaterAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken) =>
        db.Set<InventoryItem>()
            .AnyAsync(i => i.SubscriptionId == subscriptionId && i.ResourceGroupKey == ResourceGroupNames.KeyOf(resourceGroup) && i.LastScanId >= scanId, cancellationToken);

    public async Task<IReadOnlyList<byte[]>> ListNotSeenHashesAsync(Guid subscriptionId, string resourceGroup, int scanId, int maxCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        return await db.Set<InventoryItem>()
            .Where(i => i.SubscriptionId == subscriptionId && i.ResourceGroupKey == ResourceGroupNames.KeyOf(resourceGroup) && i.LastScanId < scanId)
            .OrderBy(i => i.ResourceIdHash)
            .Take(maxCount)
            .Select(i => i.ResourceIdHash)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<int> DeleteNotSeenAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken) =>
        db.Set<InventoryItem>()
            .Where(i => i.SubscriptionId == subscriptionId && i.ResourceGroupKey == ResourceGroupNames.KeyOf(resourceGroup) && i.LastScanId < scanId)
            .ExecuteDeleteAsync(cancellationToken);

    public async Task<IReadOnlyList<InventoryGroupCount>> CountPerGroupAsync(CancellationToken cancellationToken)
    {
        var counts = await db.Set<InventoryItem>()
            .GroupBy(i => new { i.SubscriptionId, i.ResourceGroupKey })
            .Select(g => new { g.Key.SubscriptionId, g.Key.ResourceGroupKey, ResourceGroup = g.Min(i => i.ResourceGroup)!, Rows = g.Count() })
            .OrderBy(g => g.ResourceGroup).ThenBy(g => g.SubscriptionId).ThenBy(g => g.ResourceGroupKey)
            .Take(InventoryItem.GroupsMaxCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. counts.Select(g => new InventoryGroupCount(g.SubscriptionId, g.ResourceGroup, g.Rows))];
    }

    public async Task<IReadOnlyList<string>> ListTypesAsync(InventoryScope scope, bool includeHidden, CancellationToken cancellationToken) =>
        await WithoutHiddenTypes(db.Set<InventoryItem>().AsNoTracking(), includeHidden)
            .Visible(db, scope)
            .Select(i => i.Type)
            .Distinct()
            .OrderBy(type => type)
            .Take(InventoryItem.TypesMaxCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public Task<int> DeleteGroupAsync(Guid subscriptionId, string resourceGroup, CancellationToken cancellationToken) =>
        db.Set<InventoryItem>()
            .Where(i => i.SubscriptionId == subscriptionId && i.ResourceGroupKey == ResourceGroupNames.KeyOf(resourceGroup))
            .ExecuteDeleteAsync(cancellationToken);

    private IQueryable<InventoryItem> Filter(InventoryItemFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var query = WithoutHiddenTypes(db.Set<InventoryItem>(), filter.IncludeHidden);
        if (filter.ResourceGroup is { } resourceGroup)
        {
            query = query.Where(i => i.ResourceGroupKey == ResourceGroupNames.KeyOf(resourceGroup));
        }

        if (filter.Type is { } type)
        {
            query = query.Where(i => i.Type == type);
        }

        if (filter.NameContains is { } text)
        {
            // LIKE with the user's wildcards escaped. A leading wildcard means a scan: fine for thousands of rows,
            // full-text search if it grows much larger.
            query = query.Where(i => i.Name.Contains(text));
        }

        return query;
    }

    // NOT IN over one parameter per hidden type (EF Core 10's default for a parameterized collection): the list lives in
    // code, so a computed column would need a migration for every change. Type's default collation ignores case, as Azure does.
    private static IQueryable<InventoryItem> WithoutHiddenTypes(IQueryable<InventoryItem> query, bool includeHidden)
    {
        if (includeHidden)
        {
            return query;
        }

        var hidden = ResourceTypes.HiddenTypes;
        return query.Where(i => !hidden.Contains(i.Type));
    }

    private static IQueryable<InventoryItem> Order(IQueryable<InventoryItem> query, InventoryItemSort sort, bool descending) =>
        (sort, descending) switch
        {
            (InventoryItemSort.ResourceGroup, false) => query.OrderBy(i => i.ResourceGroup).ThenBy(i => i.Id),
            (InventoryItemSort.ResourceGroup, true) => query.OrderByDescending(i => i.ResourceGroup).ThenByDescending(i => i.Id),
            (InventoryItemSort.Type, false) => query.OrderBy(i => i.Type).ThenBy(i => i.Id),
            (InventoryItemSort.Type, true) => query.OrderByDescending(i => i.Type).ThenByDescending(i => i.Id),
            (InventoryItemSort.LastSeen, false) => query.OrderBy(i => i.LastSeenAtUtc).ThenBy(i => i.Id),
            (InventoryItemSort.LastSeen, true) => query.OrderByDescending(i => i.LastSeenAtUtc).ThenByDescending(i => i.Id),
            (_, true) => query.OrderByDescending(i => i.Name).ThenByDescending(i => i.Id),
            _ => query.OrderBy(i => i.Name).ThenBy(i => i.Id),
        };
}

internal sealed class InventoryScanRepository(PlatformDbContext db) : IInventoryScanRepository
{
    public void Add(InventoryScan scan) => db.Set<InventoryScan>().Add(scan);

    public Task<InventoryScan?> GetForUpdateAsync(int inventoryScanId, CancellationToken cancellationToken) =>
        db.Set<InventoryScan>().AsTracking().FirstOrDefaultAsync(s => s.Id == inventoryScanId, cancellationToken);

    public Task<bool> AnyNewerInGroupAsync(Guid subscriptionId, string resourceGroup, int inventoryScanId, CancellationToken cancellationToken) =>
        db.Set<InventoryScan>()
            .AnyAsync(s => s.SubscriptionId == subscriptionId && s.ResourceGroupKey == ResourceGroupNames.KeyOf(resourceGroup) && s.Id > inventoryScanId, cancellationToken);

    public Task<TResult?> GetLatestAsync<TResult>(InventoryScope scope, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<InventoryScan>()
            .Where(s => s.Kind == InventoryScanKind.Scan)
            .Visible(db, scope)
            .OrderByDescending(s => s.StartedAtUtc).ThenByDescending(s => s.Id)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<IReadOnlyList<TResult>> ListLatestFailedPerGroupAsync<TResult>(InventoryScope scope, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken) =>
        ListInGroupOrderAsync(LatestPerGroup().Where(s => s.Status == InventoryScanStatus.Failed).Visible(db, scope), selector, cancellationToken);

    public async Task<IReadOnlyList<TResult>> ListLatestNotCompletedPerGroupAsync<TResult>(int afterInventoryScanId, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await LatestPerGroup()
            .Where(s => s.Status != InventoryScanStatus.Completed && s.Id > afterInventoryScanId)
            .OrderBy(s => s.Id)
            .Take(InventoryScan.LatestPerGroupMaxCount)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<TResult>> ListLatestRemovalRunAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        // The run is the newest removal by id over every record, not only the newest per group: once its groups are all
        // scanned again, an older run must not pass for the latest; and a clock that went back must not hide it.
        var removals = db.Set<InventoryScan>().Where(s => s.Kind == InventoryScanKind.Removal && s.ItemsRemoved > 0);
        var run = LatestPerGroup().Where(s => s.Kind == InventoryScanKind.Removal && s.ItemsRemoved > 0
            && s.StartedAtUtc == removals.OrderByDescending(r => r.Id).Select(r => r.StartedAtUtc).FirstOrDefault());
        return ListInGroupOrderAsync(run, selector, cancellationToken);
    }

    public async Task<IReadOnlyList<TResult>> ListRemovalsInRunAsync<TResult>(int inventoryRunId, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<InventoryScan>()
            .Where(s => s.InventoryRunId == inventoryRunId && s.Kind == InventoryScanKind.Removal)
            .OrderBy(s => s.Id)
            .Take(InventoryItem.GroupsMaxCount)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TResult>> ListLatestInGroupsAsync<TResult>(
        IReadOnlyCollection<InventoryGroupKey> groups,
        Expression<Func<InventoryScan, TResult>> selector,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups.Count, InventoryScan.LatestPerGroupMaxCount, nameof(groups));
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);

        // One TOP(1) seek per (subscription, group key) pair, joined by UNION ALL: grouping the pairs' whole history
        // instead read every record of every group and spilled to tempdb (measured on 146,000 scans).
        var scans = db.Set<InventoryScan>();
        IQueryable<InventoryScan>? newest = null;
        foreach (var group in groups)
        {
            var subscriptionId = group.SubscriptionId;
            var key = ResourceGroupNames.KeyOf(group.ResourceGroup);
            var one = scans.Where(s => s.SubscriptionId == subscriptionId && s.ResourceGroupKey == key).OrderByDescending(s => s.Id).Take(1);
            newest = newest is null ? one : newest.Concat(one);
        }

        if (newest is null)
        {
            return [];
        }

        return await newest
            .OrderBy(s => s.ResourceGroup).ThenBy(s => s.SubscriptionId).ThenBy(s => s.Id)
            .Take(InventoryScan.LatestPerGroupMaxCount)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<InventoryGroupKey>> ListScannedAmongAsync(IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups.Count, InventoryScan.LatestPerGroupMaxCount, nameof(groups));

        // One TOP(1) seek per pair, as ListLatestInGroupsAsync does.
        var scans = db.Set<InventoryScan>();
        IQueryable<InventoryScan>? newestCompleted = null;
        foreach (var group in groups)
        {
            var subscriptionId = group.SubscriptionId;
            var key = ResourceGroupNames.KeyOf(group.ResourceGroup);
            var one = scans.Where(s => s.SubscriptionId == subscriptionId && s.ResourceGroupKey == key && s.Status == InventoryScanStatus.Completed)
                .OrderByDescending(s => s.Id).Take(1);
            newestCompleted = newestCompleted is null ? one : newestCompleted.Concat(one);
        }

        if (newestCompleted is null)
        {
            return [];
        }

        var found = await newestCompleted
            .Where(s => s.Kind == InventoryScanKind.Scan)
            .Select(s => new { s.SubscriptionId, s.ResourceGroupKey })
            .OrderBy(s => s.ResourceGroupKey).ThenBy(s => s.SubscriptionId)
            .Take(InventoryScan.LatestPerGroupMaxCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. groups.Where(g => found.Any(f => f.SubscriptionId == g.SubscriptionId && f.ResourceGroupKey == ResourceGroupNames.KeyOf(g.ResourceGroup)))];
    }

    public async Task<int> DeleteExpiredAsync(DateTimeOffset startedBeforeUtc, int? latestFinishedRunId, int maxCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);

        var scans = db.Set<InventoryScan>();
        var items = db.Set<InventoryItem>();
        var outsideKeptRuns = latestFinishedRunId is { } runId
            ? scans.Where(s => s.InventoryRunId == null || s.InventoryRunId < runId)
            : scans.Where(s => s.InventoryRunId == null);
        var expired = outsideKeptRuns.Where(s => s.StartedAtUtc < startedBeforeUtc
            && scans.Any(newer => newer.SubscriptionId == s.SubscriptionId && newer.ResourceGroupKey == s.ResourceGroupKey && newer.Id > s.Id)
            // A row's last scan is always a scan of the row's own group; matching the group too makes the check a seek.
            && !items.Any(i => i.SubscriptionId == s.SubscriptionId && i.ResourceGroupKey == s.ResourceGroupKey && i.LastScanId == s.Id)
            && s.Id != scans.Where(r => r.Kind == InventoryScanKind.Removal && r.ItemsRemoved > 0).OrderByDescending(r => r.Id).Select(r => r.Id).FirstOrDefault()
            && s.Id != scans.Where(l => l.Kind == InventoryScanKind.Scan).OrderByDescending(l => l.StartedAtUtc).ThenByDescending(l => l.Id).Select(l => l.Id).FirstOrDefault());
        // Bounded by the batch's highest id: a retried delete re-checks the same rows instead of taking the next batch.
        var upTo = await expired.OrderBy(s => s.Id).Take(maxCount).Select(s => (int?)s.Id).MaxAsync(cancellationToken).ConfigureAwait(false);
        return upTo is { } lastId
            ? await expired.Where(s => s.Id <= lastId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false)
            : 0;
    }

    // Filtered before the cap: every group keeps its records, so a cap over all groups would hide a failure sorting after the 100th.
    // One row past the cap tells the page the list is cut.
    private async Task<IReadOnlyList<TResult>> ListInGroupOrderAsync<TResult>(IQueryable<InventoryScan> query, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await query
            .OrderBy(s => s.ResourceGroup).ThenBy(s => s.SubscriptionId).ThenBy(s => s.Id)
            .Take(InventoryScan.LatestPerGroupMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private IQueryable<InventoryScan> LatestPerGroup()
    {
        var scans = db.Set<InventoryScan>();
        return scans.Where(s => !scans.Any(newer => newer.SubscriptionId == s.SubscriptionId && newer.ResourceGroupKey == s.ResourceGroupKey && newer.Id > s.Id));
    }
}

internal sealed class InventoryRunRepository(PlatformDbContext db) : IInventoryRunRepository
{
    public void Add(InventoryRun run) => db.Set<InventoryRun>().Add(run);

    public Task<InventoryRun?> GetForUpdateAsync(int inventoryRunId, CancellationToken cancellationToken) =>
        db.Set<InventoryRun>().AsTracking().FirstOrDefaultAsync(r => r.Id == inventoryRunId, cancellationToken);

    public Task<InventoryRun?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        db.Set<InventoryRun>().AsTracking().FirstOrDefaultAsync(r => r.CreationKey == creationKey, cancellationToken);

    public Task<TResult?> GetLatestFinishedAsync<TResult>(Expression<Func<InventoryRun, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<InventoryRun>()
            .Where(r => r.FinishedAtUtc != null)
            .OrderByDescending(r => r.Id)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<int> GetLatestIdAsync(CancellationToken cancellationToken) =>
        await db.Set<InventoryRun>().MaxAsync(r => (int?)r.Id, cancellationToken).ConfigureAwait(false) ?? 0;

    public Task<bool> AnyBetweenAsync(int afterInventoryRunId, int beforeInventoryRunId, CancellationToken cancellationToken) =>
        db.Set<InventoryRun>().AnyAsync(r => r.Id > afterInventoryRunId && r.Id < beforeInventoryRunId, cancellationToken);

    public async Task<int> DeleteExpiredAsync(DateTimeOffset finishedBeforeUtc, int latestFinishedRunId, int maxCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);

        var scans = db.Set<InventoryScan>();
        var expired = db.Set<InventoryRun>().Where(r => r.Id < latestFinishedRunId
            && r.FinishedAtUtc < finishedBeforeUtc
            && !scans.Any(s => s.InventoryRunId == r.Id));
        var upTo = await expired.OrderBy(r => r.Id).Take(maxCount).Select(r => (int?)r.Id).MaxAsync(cancellationToken).ConfigureAwait(false);
        return upTo is { } lastId
            ? await expired.Where(r => r.Id <= lastId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false)
            : 0;
    }
}
