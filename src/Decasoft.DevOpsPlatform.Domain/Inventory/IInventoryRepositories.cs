using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Inventory;

/// <summary>The inventory grid's sortable columns: a closed list, each backed by an index (docs/17).</summary>
public enum InventoryItemSort
{
    Name = 0,
    ResourceGroup = 1,
    Type = 2,
    LastSeen = 3,
}

/// <summary>
/// What the inventory grid may filter on. Contains no user or visibility fields: those are set by the
/// Application service, never by the UI (docs/17).
/// </summary>
public sealed record InventoryItemFilter(string? ResourceGroup = null, string? Type = null, string? NameContains = null);

public interface IInventoryItemRepository
{
    /// <summary>One page of rows, ordered by the sort plus Id so pages never skip or repeat rows.</summary>
    Task<IReadOnlyList<TResult>> ListPageAsync<TResult>(
        InventoryItemFilter filter,
        PageRequest<InventoryItemSort> page,
        Expression<Func<InventoryItem, TResult>> selector,
        CancellationToken cancellationToken);

    Task<int> CountAsync(InventoryItemFilter filter, CancellationToken cancellationToken);

    /// <summary>The tracked rows whose resource ID hash is in <paramref name="resourceIdHashes"/> (one sync batch).</summary>
    Task<IReadOnlyList<InventoryItem>> GetForUpdateByHashesAsync(IReadOnlyCollection<byte[]> resourceIdHashes, CancellationToken cancellationToken);

    void Add(InventoryItem item);

    /// <summary>Rows of one resource group: all of them, and those the given scan has not seen.</summary>
    Task<(int Total, int NotSeen)> CountForScanAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the rows of one resource group that the completed scan did not see, as one set-based DELETE.
    /// It doesn't wait for the save: callers run it inside <c>IUnitOfWork.ExecuteInTransactionAsync</c>.
    /// </summary>
    Task<int> DeleteNotSeenAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken);
}

public interface IInventoryScanRepository
{
    void Add(InventoryScan scan);

    Task<InventoryScan?> GetForUpdateAsync(int inventoryScanId, CancellationToken cancellationToken);

    /// <summary>The most recent scan of any status, or null when the inventory was never scanned.</summary>
    Task<TResult?> GetLatestAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken);
}
