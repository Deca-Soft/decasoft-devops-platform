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
/// hash, and deletions happen only when a scan completes or a group leaves the configuration. <see cref="StartAsync"/> is
/// not: each call inserts a scan.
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
    public Task<int> StartAsync(ResourceGroupScope scope, int inventoryRunId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return AddAsync(InventoryScan.Start(scope.SubscriptionId, scope.ResourceGroupName, time.GetUtcNow(), inventoryRunId), cancellationToken);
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

        var existing = await items.GetForUpdateByHashesAsync([.. byHash.Values.Select(v => v.Hash)], cancellationToken).ConfigureAwait(false);
        var existingByHash = existing.ToDictionary(i => Convert.ToHexString(i.ResourceIdHash), StringComparer.Ordinal);

        var now = time.GetUtcNow();
        int added = 0, updated = 0, skipped = 0;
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

        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        return new InventoryBatchResult(added, updated, skipped);
    }

    /// <summary>
    /// Deletes what the scan did not see and completes it in one transaction. When the deletions look like lost read
    /// access and no Admin approved these counts, it deletes nothing, fails the scan, records the refusal and throws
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
                if (!await PassesGuardAsync(InventoryRemovalGuard.GroupScan, scope.SubscriptionId, scope.ResourceGroupName, plausible, counts, scan.InventoryRunId, ct).ConfigureAwait(false))
                {
                    scan.Fail(itemsSeen, InventoryScan.RemovalImplausibleCode, time.GetUtcNow());
                    refused = counts;
                    return;
                }

                removed = await items.DeleteNotSeenAsync(scope.SubscriptionId, scope.ResourceGroupName, inventoryScanId, ct).ConfigureAwait(false);
                scan.Complete(itemsSeen, removed, time.GetUtcNow());
            },
            cancellationToken).ConfigureAwait(false);

        return refused is { } refusal ? throw InventoryScan.RemovalImplausible(refusal.Total, refusal.NotSeen) : removed;
    }

    /// <summary>
    /// False when the removal is refused: the refusal is recorded (or kept, when the same counts already wait for an Admin)
    /// and the caller deletes nothing. A matching approval is used up and audited, saved before the caller deletes.
    /// </summary>
    private async Task<bool> PassesGuardAsync(
        InventoryRemovalGuard guard, Guid? subscriptionId, string? resourceGroup, bool plausible, (int Total, int Removing) counts, int? inventoryRunId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var refusal = await refusals.GetForUpdateByTargetAsync(guard, subscriptionId, resourceGroup, cancellationToken).ConfigureAwait(false);
        if (plausible)
        {
            refusal?.Close(now);
            return true;
        }

        if (refusal is not null && inventoryRunId is { } runId && refusal.Approves(counts.Total, counts.Removing, now)
            && await IsNextRunAsync(refusal, runId, cancellationToken).ConfigureAwait(false))
        {
            refusal.Use(counts.Total, counts.Removing, runId, now);
            audit.Add(AuditEntry.RemovalApprovalUsed(Guid.NewGuid(), refusal, runId, now));
            // The ledger row is written before the delete it records (docs/17 "Security patterns in code").
            await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (refusal is null)
        {
            refusals.Add(guard == InventoryRemovalGuard.GroupScan
                ? InventoryRemovalRefusal.ForGroupScan(Guid.NewGuid(), subscriptionId ?? Guid.Empty, resourceGroup ?? string.Empty, counts.Total, counts.Removing, inventoryRunId, now)
                : InventoryRemovalRefusal.ForUnconfiguredGroups(Guid.NewGuid(), counts.Total, counts.Removing, inventoryRunId, now));
        }
        else
        {
            refusal.Refuse(counts.Total, counts.Removing, inventoryRunId, now);
        }

        return false;
    }

    // Run ids are IDENTITY values, which skip after a restart: "next" means no other run in between, not id + 1.
    private async Task<bool> IsNextRunAsync(InventoryRemovalRefusal refusal, int inventoryRunId, CancellationToken cancellationToken) =>
        refusal.LatestRunIdAtApproval is { } latest
        && (inventoryRunId == latest
            || (inventoryRunId > latest && !await runs.AnyBetweenAsync(latest, inventoryRunId, cancellationToken).ConfigureAwait(false)));

    /// <summary>
    /// Each removed group gets a removal record, so its last failed scan no longer shows.
    /// Repeating it finds nothing left to do.
    /// </summary>
    public Task<IReadOnlyList<UnconfiguredGroupRemoval>> RemoveUnconfiguredGroupsAsync(IReadOnlyList<ResourceGroupScope> configured, int inventoryRunId, CancellationToken cancellationToken) =>
        RemoveUnconfiguredGroupsCoreAsync(configured, inventoryRunId, cancellationToken);

    /// <summary>Removal records outside a run: a test seam, never called by the job.</summary>
    internal Task<IReadOnlyList<UnconfiguredGroupRemoval>> RemoveUnconfiguredGroupsAsync(IReadOnlyList<ResourceGroupScope> configured, CancellationToken cancellationToken) =>
        RemoveUnconfiguredGroupsCoreAsync(configured, inventoryRunId: null, cancellationToken);

    private async Task<IReadOnlyList<UnconfiguredGroupRemoval>> RemoveUnconfiguredGroupsCoreAsync(IReadOnlyList<ResourceGroupScope> configured, int? inventoryRunId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configured);
        if (configured.Count == 0)
        {
            throw new DomainException(InventoryScan.UnconfiguredRemovalRefusedCode, DomainErrorKind.Rule, "No resource group is configured, so nothing was deleted.");
        }

        var removals = new List<UnconfiguredGroupRemoval>();
        (int Total, int Removing)? refused = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                removals.Clear();
                refused = null;
                var groups = await items.CountPerGroupAsync(ct).ConfigureAwait(false);
                if (groups.Count >= InventoryItem.GroupsMaxCount)
                {
                    throw new DomainException(InventoryScan.UnconfiguredRemovalRefusedCode, DomainErrorKind.Rule, "Too many resource groups to judge a removal, so nothing was deleted.");
                }

                var notCompleted = await ListLatestNotCompletedPerGroupAsync(ct).ConfigureAwait(false);

                var withRows = groups.Where(g => !IsConfigured(configured, g.SubscriptionId, g.ResourceGroup)).ToList();
                (int Total, int Removing) counts = (groups.Sum(g => g.Rows), withRows.Sum(g => g.Rows));
                var plausible = InventoryScan.IsPlausibleUnconfiguredRemoval(counts.Total, counts.Removing);
                if (!await PassesGuardAsync(InventoryRemovalGuard.UnconfiguredGroups, subscriptionId: null, resourceGroup: null, plausible, counts, inventoryRunId, ct).ConfigureAwait(false))
                {
                    refused = counts;
                    return;
                }

                var now = time.GetUtcNow();
                foreach (var group in withRows)
                {
                    var removed = await items.DeleteGroupAsync(group.SubscriptionId, group.ResourceGroup, ct).ConfigureAwait(false);
                    Record(group.SubscriptionId, group.ResourceGroup, removed, now);
                }

                foreach (var scan in notCompleted.Where(s => !IsConfigured(configured, s.SubscriptionId, s.ResourceGroup)
                    && !withRows.Any(g => SameGroup(g.SubscriptionId, g.ResourceGroup, s.SubscriptionId, s.ResourceGroup))))
                {
                    Record(scan.SubscriptionId, scan.ResourceGroup, 0, now);
                }
            },
            cancellationToken).ConfigureAwait(false);

        return refused is { } refusal ? throw InventoryScan.UnconfiguredRemovalRefused(refusal.Total, refusal.Removing) : removals;

        void Record(Guid subscriptionId, string resourceGroup, int removed, DateTimeOffset now)
        {
            scans.Add(inventoryRunId is { } runId
                ? InventoryScan.RecordRemoval(subscriptionId, resourceGroup, removed, now, runId)
                : InventoryScan.RecordRemoval(subscriptionId, resourceGroup, removed, now));
            removals.Add(new UnconfiguredGroupRemoval(subscriptionId, resourceGroup, removed));
        }
    }

    private async Task<IReadOnlyList<(Guid SubscriptionId, string ResourceGroup)>> ListLatestNotCompletedPerGroupAsync(CancellationToken cancellationToken)
    {
        var groups = new List<(Guid SubscriptionId, string ResourceGroup)>();
        var afterId = 0;
        while (true)
        {
            var page = await scans.ListLatestNotCompletedPerGroupAsync(afterId, s => new { s.Id, s.SubscriptionId, s.ResourceGroup }, cancellationToken).ConfigureAwait(false);
            groups.AddRange(page.Select(s => (s.SubscriptionId, s.ResourceGroup)));
            if (groups.Count >= InventoryItem.GroupsMaxCount)
            {
                throw new DomainException(InventoryScan.UnconfiguredRemovalRefusedCode, DomainErrorKind.Rule, "Too many resource groups with a failed or running scan to judge a removal, so nothing was deleted.");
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

    // Azure resource group names ignore case, and so does the database collation the scans delete with.
    private static bool SameGroup(Guid subscriptionA, string groupA, Guid subscriptionB, string groupB) =>
        subscriptionA == subscriptionB && string.Equals(groupA, groupB, StringComparison.OrdinalIgnoreCase);

    public async Task FailAsync(int inventoryScanId, int itemsSeen, string failureCode, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);

        var scan = await LoadAsync(inventoryScanId, cancellationToken).ConfigureAwait(false);
        if (scan.Status != InventoryScanStatus.Running)
        {
            // Already finished (for example the completion committed and the error came after): keep that result.
            return;
        }

        var now = time.GetUtcNow();
        scan.Fail(itemsSeen, failureCode, now);
        // This run was the one an approval of the group's removal was for, so the approval goes with it.
        var refusal = await refusals.GetForUpdateByTargetAsync(InventoryRemovalGuard.GroupScan, scan.SubscriptionId, scan.ResourceGroup, cancellationToken).ConfigureAwait(false);
        refusal?.Expire(now);
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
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
