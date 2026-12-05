using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Inventory;

/// <summary>Each value has its own index: a new sort needs a new index.</summary>
public enum InventoryItemSort
{
    Name = 0,
    ResourceGroup = 1,
    Type = 2,
    LastSeen = 3,
}

/// <summary>No user or visibility fields: the Application service sets those, never the UI.</summary>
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

    Task<IReadOnlyList<InventoryItem>> GetForUpdateByHashesAsync(IReadOnlyCollection<byte[]> resourceIdHashes, CancellationToken cancellationToken);

    void Add(InventoryItem item);

    Task<(int Total, int NotSeen)> CountForScanAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken);

    /// <summary>Deletes at once, not on save: call it inside <c>IUnitOfWork.ExecuteInTransactionAsync</c>.</summary>
    Task<int> DeleteNotSeenAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken);
}

public interface IInventoryScanRepository
{
    void Add(InventoryScan scan);

    Task<InventoryScan?> GetForUpdateAsync(int inventoryScanId, CancellationToken cancellationToken);

    Task<TResult?> GetLatestAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>The newest scan of each resource group, by group, at most <see cref="InventoryScan.LatestPerGroupMaxCount"/>.</summary>
    Task<IReadOnlyList<TResult>> ListLatestPerGroupAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken);
}
