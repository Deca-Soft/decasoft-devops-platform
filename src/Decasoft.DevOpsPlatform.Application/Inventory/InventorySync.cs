using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>
/// <see cref="ApplyBatchAsync"/> and <see cref="CompleteAsync"/> are safe to repeat: rows are upserted by resource ID
/// hash, and deletions happen only when a scan completes or a group leaves what the sync scans. Starting a group again in
/// the same run returns the scan still running; a start outside a run (a test seam) inserts a scan each time.
/// </summary>
public sealed class InventorySync(
    IInventoryItemRepository items,
    IInventoryScanRepository scans,
    IInventoryRunRepository runs,
    IInventoryRemovalRefusalRepository refusals,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    TimeProvider time)
{
    public async Task<int> StartAsync(ResourceGroupScope scope, int inventoryRunId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var startedId = 0;
        InventoryScan? added = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                added = null;
                // A retry after a commit whose answer was lost finds the scan the first attempt started: a run scans a group once.
                var latest = await scans.ListLatestInGroupsAsync(
                    [new InventoryGroupKey(scope.SubscriptionId, scope.ResourceGroupName)], s => new { s.Id, s.Kind, s.Status, s.InventoryRunId }, ct).ConfigureAwait(false);
                if (latest is [{ Kind: InventoryScanKind.Scan, Status: InventoryScanStatus.Running } started] && started.InventoryRunId == inventoryRunId)
                {
                    startedId = started.Id;
                    return;
                }

                added = InventoryScan.Start(scope.SubscriptionId, scope.ResourceGroupName, time.GetUtcNow(), inventoryRunId);
                scans.Add(added);
            },
            cancellationToken).ConfigureAwait(false);
        return added?.Id ?? startedId;
    }

    /// <summary>A scan outside a run: a test seam, never called by the job.</summary>
    internal Task<int> StartAsync(ResourceGroupScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return AddAsync(InventoryScan.Start(scope.SubscriptionId, scope.ResourceGroupName, time.GetUtcNow()), cancellationToken);
    }

    private async Task<int> AddAsync(InventoryScan scan, CancellationToken cancellationToken)
    {
        scans.Add(scan);
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        return scan.Id;
    }

    /// <summary>
    /// Refuses a scan whose id doesn't come after everything of its group: deletions and the group's newest record are
    /// decided by id order (docs/17 "Database"). Changes nothing; the caller marks the scan failed.
    /// </summary>
    public async Task EnsureNewestAsync(int inventoryScanId, ResourceGroupScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        if (await items.AnySeenByScanOrLaterAsync(scope.SubscriptionId, scope.ResourceGroupName, inventoryScanId, cancellationToken).ConfigureAwait(false)
            || await scans.AnyNewerInGroupAsync(scope.SubscriptionId, scope.ResourceGroupName, inventoryScanId, cancellationToken).ConfigureAwait(false))
        {
            throw new DomainException(InventoryScan.ScanIdNotNewerCode, DomainErrorKind.Rule, "The scan's id is not newer than its group's rows and records, so it did not run and nothing was deleted.");
        }
    }

    public async Task<InventoryBatchResult> ApplyBatchAsync(
        int inventoryScanId,
        ResourceGroupScope scope,
        IReadOnlyList<InventoryResource> batch,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Count == 0)
        {
            return new InventoryBatchResult(0, 0, 0);
        }

        // Paging can return the same resource twice; the last copy wins.
        var byHash = new Dictionary<string, (byte[] Hash, InventoryResource Resource)>(StringComparer.Ordinal);
        foreach (var resource in batch)
        {
            var hash = InventoryItem.HashResourceId(resource.ResourceId);
            byHash[Convert.ToHexString(hash)] = (hash, resource);
        }

        var now = time.GetUtcNow();
        int added = 0, updated = 0, skipped = 0;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                // A retry after a commit whose answer was lost finds the rows the first attempt added, and refreshes them.
                (added, updated, skipped) = (0, 0, 0);
                var existing = await items.GetForUpdateByHashesAsync([.. byHash.Values.Select(v => v.Hash)], ct).ConfigureAwait(false);
                var existingByHash = existing.ToDictionary(i => Convert.ToHexString(i.ResourceIdHash), StringComparer.Ordinal);
                foreach (var (key, (_, resource)) in byHash)
                {
                    var tags = TagsToJson(resource.Tags);
                    existingByHash.TryGetValue(key, out var item);
                    try
                    {
                        if (item is not null)
                        {
                            item.Refresh(resource.Name, resource.Type, resource.Location, tags, inventoryScanId, now);
                            updated++;
                        }
                        else
                        {
                            items.Add(InventoryItem.Create(
                                resource.ResourceId, scope.SubscriptionId, scope.ResourceGroupName,
                                resource.Name, resource.Type, resource.Location, tags, inventoryScanId, now));
                            added++;
                        }
                    }
                    catch (DomainException error) when (error.Kind == DomainErrorKind.Validation)
                    {
                        // One resource the table can't hold must not fail the whole scan (and block its deletions forever).
                        // A known row keeps its last good values and counts as seen, so it isn't deleted.
                        item?.MarkSeen(inventoryScanId, now);
                        skipped++;
                    }
                }
            },
            cancellationToken).ConfigureAwait(false);
        return new InventoryBatchResult(added, updated, skipped);
    }

    /// <summary>
    /// Deletes what the scan did not see and completes it in one transaction. When the deletions look like lost read
    /// access and no Admin approved exactly these rows, it deletes nothing, fails the scan, records the refusal and throws
    /// <see cref="InventoryScan.RemovalImplausibleCode"/>. Repeating it returns, or throws, the first result.
    /// </summary>
    public async Task<int> CompleteAsync(int inventoryScanId, ResourceGroupScope scope, int itemsSeen, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var removed = 0;
        (int Total, int NotSeen)? refused = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                refused = null;
                // Loaded inside the operation: on a retry it starts again from an empty change tracker.
                var scan = await LoadAsync(inventoryScanId, ct).ConfigureAwait(false);
                if (scan.Status == InventoryScanStatus.Completed)
                {
                    removed = scan.ItemsRemoved;
                    return;
                }

                var counts = await items.CountForScanAsync(scope.SubscriptionId, scope.ResourceGroupName, inventoryScanId, ct).ConfigureAwait(false);
                if (scan is { Status: InventoryScanStatus.Failed, FailureCode: InventoryScan.RemovalImplausibleCode })
                {
                    refused = counts;
                    return;
                }

                var plausible = InventoryScan.IsPlausibleRemoval(itemsSeen, counts.Total, counts.NotSeen);
                var (passed, used) = await PassesGuardAsync(
                    InventoryRemovalGuard.GroupScan, scope.SubscriptionId, scope.ResourceGroupName, plausible,
                    async innerCt =>
                    {
                        var hashes = await items.ListNotSeenHashesAsync(
                            scope.SubscriptionId, scope.ResourceGroupName, inventoryScanId, InventoryRemovalRefusal.MaxApprovableRows + 1, innerCt).ConfigureAwait(false);
                        var hash = hashes.Count > InventoryRemovalRefusal.MaxApprovableRows ? null : InventoryRemovalRefusal.HashRows(hashes);
                        return new Removal(InventoryRemovalRefusalReason.Implausible, counts.Total, counts.NotSeen, hash, Groups: null);
                    },
                    scan.InventoryRunId,
                    ct).ConfigureAwait(false);
                if (!passed)
                {
                    scan.Fail(itemsSeen, InventoryScan.RemovalImplausibleCode, time.GetUtcNow());
                    refused = counts;
                    return;
                }

                removed = await items.DeleteNotSeenAsync(scope.SubscriptionId, scope.ResourceGroupName, inventoryScanId, ct).ConfigureAwait(false);
                EnsureApprovedCount(used, removed);
                scan.Complete(itemsSeen, removed, time.GetUtcNow());
            },
            cancellationToken).ConfigureAwait(false);

        return refused is { } refusal ? throw InventoryScan.RemovalImplausible(refusal.Total, refusal.NotSeen) : removed;
    }

    private sealed record Removal(InventoryRemovalRefusalReason Reason, int Total, int Removing, byte[]? Hash, string? Groups);

    /// <summary>
    /// Passed is false when the removal is refused: the refusal is recorded (or kept, when the same removal already waits
    /// for an Admin) and the caller deletes nothing. An approval of exactly this removal is used up and audited, saved
    /// before the caller deletes, and returned so the caller can check what it deleted.
    /// </summary>
    private async Task<(bool Passed, InventoryRemovalRefusal? Used)> PassesGuardAsync(
        InventoryRemovalGuard guard,
        Guid? subscriptionId,
        string? resourceGroup,
        bool plausible,
        Func<CancellationToken, Task<Removal>> describe,
        int? inventoryRunId,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var refusal = await refusals.GetForUpdateByTargetAsync(guard, subscriptionId, resourceGroup, cancellationToken).ConfigureAwait(false);
        if (plausible)
        {
            refusal?.Close(now);
            return (true, null);
        }

        var removal = await describe(cancellationToken).ConfigureAwait(false);
        if (refusal is { Status: InventoryRemovalRefusalStatus.Approved, LatestRunIdAtApproval: { } latest } && inventoryRunId is { } runId && removal.Hash is { } hash)
        {
            var anotherRun = runId > latest && await runs.AnyBetweenAsync(latest, runId, cancellationToken).ConfigureAwait(false);
            if (refusal.CanUse(hash, runId, anotherRun, now))
            {
                refusal.Use(hash, runId, anotherRun, now);
                audit.Add(AuditEntry.RemovalApprovalUsed(refusal, runId, now));
                // The ledger row is written before the delete it records (docs/17 "Security patterns in code").
                await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
                return (true, refusal);
            }
        }

        Refuse(refusal, guard, subscriptionId, resourceGroup, removal, inventoryRunId, now);
        return (false, null);
    }

    private void Refuse(
        InventoryRemovalRefusal? existing, InventoryRemovalGuard guard, Guid? subscriptionId, string? resourceGroup, Removal removal, int? inventoryRunId, DateTimeOffset now)
    {
        if (existing is not null)
        {
            existing.Refuse(removal.Reason, removal.Total, removal.Removing, removal.Hash, removal.Groups, inventoryRunId, now);
            return;
        }

        refusals.Add(guard == InventoryRemovalGuard.GroupScan
            ? InventoryRemovalRefusal.ForGroupScan(Guid.NewGuid(), subscriptionId ?? Guid.Empty, resourceGroup ?? string.Empty, removal.Total, removal.Removing, removal.Hash, inventoryRunId, now)
            : InventoryRemovalRefusal.ForUnconfiguredGroups(Guid.NewGuid(), removal.Reason, removal.Total, removal.Removing, removal.Hash, removal.Groups, inventoryRunId, now));
    }

    // The hash covered the rows when they were counted; a different number deleted means the approval didn't cover what
    // went, so the whole transaction, use and ledger row included, rolls back.
    private static void EnsureApprovedCount(InventoryRemovalRefusal? used, int deleted)
    {
        if (used is not null && deleted != used.Removing)
        {
            throw new DomainException(
                InventoryRemovalRefusal.ApprovedRemovalChangedCode,
                DomainErrorKind.Rule,
                $"The approved removal of {used.Removing} rows would have deleted {deleted}, so nothing was deleted.");
        }
    }

    /// <summary>
    /// Each removed group gets a removal record, so its last failed scan no longer shows, and its refusal closes.
    /// Repeating it in the same run removes nothing more and returns what the run removed.
    /// </summary>
    public Task<IReadOnlyList<UnconfiguredGroupRemoval>> RemoveUnconfiguredGroupsAsync(IReadOnlyList<ResourceGroupScope> configured, int inventoryRunId, CancellationToken cancellationToken) =>
        RemoveUnconfiguredGroupsCoreAsync(configured, inventoryRunId, cancellationToken);

    /// <summary>Removal records outside a run: a test seam, never called by the job.</summary>
    internal Task<IReadOnlyList<UnconfiguredGroupRemoval>> RemoveUnconfiguredGroupsAsync(IReadOnlyList<ResourceGroupScope> configured, CancellationToken cancellationToken) =>
        RemoveUnconfiguredGroupsCoreAsync(configured, inventoryRunId: null, cancellationToken);

    private async Task<IReadOnlyList<UnconfiguredGroupRemoval>> RemoveUnconfiguredGroupsCoreAsync(IReadOnlyList<ResourceGroupScope> configured, int? inventoryRunId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configured);

        var removals = new List<UnconfiguredGroupRemoval>();
        DomainException? refusedWith = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                removals.Clear();
                refusedWith = null;
                if (configured.Count == 0)
                {
                    await RefuseUnconfiguredAsync(InventoryRemovalRefusalReason.NoGroupConfigured, total: 0, ct).ConfigureAwait(false);
                    refusedWith = new DomainException(InventoryScan.UnconfiguredRemovalRefusedCode, DomainErrorKind.Rule, "No resource group is configured, so nothing was deleted.");
                    return;
                }

                var groups = await items.CountPerGroupAsync(ct).ConfigureAwait(false);
                var notCompleted = groups.Count >= InventoryItem.GroupsMaxCount ? null : await ListLatestNotCompletedPerGroupAsync(ct).ConfigureAwait(false);
                if (notCompleted is null)
                {
                    await RefuseUnconfiguredAsync(InventoryRemovalRefusalReason.TooManyGroups, groups.Sum(g => g.Rows), ct).ConfigureAwait(false);
                    refusedWith = new DomainException(InventoryScan.UnconfiguredRemovalRefusedCode, DomainErrorKind.Rule, "Too many resource groups to judge a removal, so nothing was deleted.");
                    return;
                }

                var withRows = groups.Where(g => !IsConfigured(configured, g.SubscriptionId, g.ResourceGroup)).ToList();
                var (total, removing) = (groups.Sum(g => g.Rows), withRows.Sum(g => g.Rows));
                var (passed, used) = await PassesGuardAsync(
                    InventoryRemovalGuard.UnconfiguredGroups, subscriptionId: null, resourceGroup: null,
                    InventoryScan.IsPlausibleUnconfiguredRemoval(total, removing),
                    _ => Task.FromResult(new Removal(
                        InventoryRemovalRefusalReason.Implausible, total, removing, InventoryRemovalRefusal.HashGroups(withRows), InventoryRemovalRefusal.DescribeGroups(withRows))),
                    inventoryRunId,
                    ct).ConfigureAwait(false);
                if (!passed)
                {
                    refusedWith = InventoryScan.UnconfiguredRemovalRefused(total, removing);
                    return;
                }

                var now = time.GetUtcNow();
                foreach (var group in withRows)
                {
                    var removed = await items.DeleteGroupAsync(group.SubscriptionId, group.ResourceGroup, ct).ConfigureAwait(false);
                    Record(group.SubscriptionId, group.ResourceGroup, removed, now);
                }

                EnsureApprovedCount(used, removals.Sum(r => r.ItemsRemoved));

                foreach (var scan in notCompleted.Where(s => !IsConfigured(configured, s.SubscriptionId, s.ResourceGroup)
                    && !withRows.Any(g => SameGroup(g.SubscriptionId, g.ResourceGroup, s.SubscriptionId, s.ResourceGroup))))
                {
                    Record(scan.SubscriptionId, scan.ResourceGroup, 0, now);
                }

                // A group no longer configured has nothing left for an Admin to approve.
                foreach (var removal in removals)
                {
                    var refusal = await refusals.GetForUpdateByTargetAsync(InventoryRemovalGuard.GroupScan, removal.SubscriptionId, removal.ResourceGroup, ct).ConfigureAwait(false);
                    refusal?.Close(now);
                }

                // A retry after a commit whose answer was lost finds nothing left to remove: what the run removed is in its records.
                if (removals.Count == 0 && inventoryRunId is { } runId)
                {
                    removals.AddRange(await scans.ListRemovalsInRunAsync(
                        runId, s => new UnconfiguredGroupRemoval(s.SubscriptionId, s.ResourceGroup, s.ItemsRemoved), ct).ConfigureAwait(false));
                }
            },
            cancellationToken).ConfigureAwait(false);

        return refusedWith is { } refusal ? throw refusal : removals;

        void Record(Guid subscriptionId, string resourceGroup, int removed, DateTimeOffset now)
        {
            scans.Add(inventoryRunId is { } runId
                ? InventoryScan.RecordRemoval(subscriptionId, resourceGroup, removed, now, runId)
                : InventoryScan.RecordRemoval(subscriptionId, resourceGroup, removed, now));
            removals.Add(new UnconfiguredGroupRemoval(subscriptionId, resourceGroup, removed));
        }

        async Task RefuseUnconfiguredAsync(InventoryRemovalRefusalReason reason, int total, CancellationToken ct)
        {
            var existing = await refusals.GetForUpdateByTargetAsync(InventoryRemovalGuard.UnconfiguredGroups, subscriptionId: null, resourceGroup: null, ct).ConfigureAwait(false);
            Refuse(existing, InventoryRemovalGuard.UnconfiguredGroups, subscriptionId: null, resourceGroup: null, new Removal(reason, total, 0, Hash: null, Groups: null), inventoryRunId, time.GetUtcNow());
        }
    }

    /// <summary>Null when too many groups have a failed or running scan to judge a removal.</summary>
    private async Task<IReadOnlyList<(Guid SubscriptionId, string ResourceGroup)>?> ListLatestNotCompletedPerGroupAsync(CancellationToken cancellationToken)
    {
        var groups = new List<(Guid SubscriptionId, string ResourceGroup)>();
        var afterId = 0;
        while (true)
        {
            var page = await scans.ListLatestNotCompletedPerGroupAsync(afterId, s => new { s.Id, s.SubscriptionId, s.ResourceGroup }, cancellationToken).ConfigureAwait(false);
            groups.AddRange(page.Select(s => (s.SubscriptionId, s.ResourceGroup)));
            if (groups.Count >= InventoryItem.GroupsMaxCount)
            {
                return null;
            }

            if (page.Count < InventoryScan.LatestPerGroupMaxCount)
            {
                return groups;
            }

            afterId = page[^1].Id;
        }
    }

    private static bool IsConfigured(IReadOnlyList<ResourceGroupScope> configured, Guid subscriptionId, string resourceGroup) =>
        configured.Any(c => SameGroup(c.SubscriptionId, c.ResourceGroupName, subscriptionId, resourceGroup));

    private static bool SameGroup(Guid subscriptionA, string groupA, Guid subscriptionB, string groupB) =>
        subscriptionA == subscriptionB && ResourceGroupNames.Same(groupA, groupB);

    public Task FailAsync(int inventoryScanId, int itemsSeen, string failureCode, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);

        return unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var scan = await LoadAsync(inventoryScanId, ct).ConfigureAwait(false);
                if (scan.Status != InventoryScanStatus.Running)
                {
                    // Already finished (for example the completion committed and the error came after, or this failure's
                    // own commit whose answer was lost): keep that result.
                    return;
                }

                var now = time.GetUtcNow();
                scan.Fail(itemsSeen, failureCode, now);
                // This run was the one an approval of the group's removal was for, so the approval goes with it.
                var refusal = await refusals.GetForUpdateByTargetAsync(InventoryRemovalGuard.GroupScan, scan.SubscriptionId, scan.ResourceGroup, ct).ConfigureAwait(false);
                refusal?.Expire(now);
            },
            cancellationToken);
    }

    // Keys in a stable order, so an unchanged resource writes the same text.
    internal static string TagsToJson(IReadOnlyDictionary<string, string> tags)
    {
        if (tags.Count == 0)
        {
            return "{}";
        }

        var ordered = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in tags)
        {
            ordered[key] = value;
        }

        return JsonSerializer.Serialize(ordered);
    }

    private async Task<InventoryScan> LoadAsync(int inventoryScanId, CancellationToken cancellationToken) =>
        await scans.GetForUpdateAsync(inventoryScanId, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainException("inventory.scan_not_found", DomainErrorKind.NotFound, "The inventory scan doesn't exist.");
}

/// <summary><see cref="Skipped"/>: resources Azure reported with values the table can't hold.</summary>
public sealed record InventoryBatchResult(int Added, int Updated, int Skipped);

public sealed record UnconfiguredGroupRemoval(Guid SubscriptionId, string ResourceGroup, int ItemsRemoved);
