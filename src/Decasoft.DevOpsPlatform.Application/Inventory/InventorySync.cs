using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>
/// The steps of one inventory scan. Each step runs in its own DI scope (one <c>DbContext</c> per batch, docs/17
/// "Large background reads"); <see cref="InventorySyncCoordinator"/> chains them. Every step is safe to repeat:
/// rows are upserted by resource ID hash, and deletions happen only when a scan completes.
/// </summary>
public sealed class InventorySync(
    IInventoryItemRepository items,
    IInventoryScanRepository scans,
    IUnitOfWork unitOfWork,
    TimeProvider time)
{
    public async Task<int> StartAsync(ResourceGroupScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var scan = InventoryScan.Start(scope.SubscriptionId, scope.ResourceGroupName, time.GetUtcNow());
        scans.Add(scan);
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        return scan.Id;
    }

    /// <summary>Upserts one batch of resources. A resource seen twice in the batch is written once.</summary>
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
    /// Deletes what the scan did not see and marks it completed, in one transaction: either both happen or neither.
    /// Refuses (and deletes nothing) when the deletions look like lost read access. Safe to repeat: a scan that is
    /// already completed returns what it removed. Returns the number of rows deleted.
    /// </summary>
    public async Task<int> CompleteAsync(int inventoryScanId, ResourceGroupScope scope, int itemsSeen, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var removed = 0;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                // Loaded inside the operation: on a retry it starts again from an empty change tracker.
                var scan = await LoadAsync(inventoryScanId, ct).ConfigureAwait(false);
                if (scan.Status == InventoryScanStatus.Completed)
                {
                    removed = scan.ItemsRemoved;
                    return;
                }

                var (total, notSeen) = await items.CountForScanAsync(scope.SubscriptionId, scope.ResourceGroupName, inventoryScanId, ct).ConfigureAwait(false);
                InventoryScan.EnsurePlausibleRemoval(itemsSeen, total, notSeen);

                removed = await items.DeleteNotSeenAsync(scope.SubscriptionId, scope.ResourceGroupName, inventoryScanId, ct).ConfigureAwait(false);
                scan.Complete(itemsSeen, removed, time.GetUtcNow());
            },
            cancellationToken).ConfigureAwait(false);

        return removed;
    }

    public async Task FailAsync(int inventoryScanId, int itemsSeen, CancellationToken cancellationToken)
    {
        var scan = await LoadAsync(inventoryScanId, cancellationToken).ConfigureAwait(false);
        if (scan.Status != InventoryScanStatus.Running)
        {
            // Already finished (for example the completion committed and the error came after): keep that result.
            return;
        }

        scan.Fail(itemsSeen, time.GetUtcNow());
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Tags as a JSON object with keys in a stable order, so an unchanged resource writes the same text.</summary>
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

/// <summary>What one batch did. <see cref="Skipped"/>: resources Azure reported with values the table can't hold.</summary>
public sealed record InventoryBatchResult(int Added, int Updated, int Skipped);
