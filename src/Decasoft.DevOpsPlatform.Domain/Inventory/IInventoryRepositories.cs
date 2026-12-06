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

public sealed record InventoryGroupCount(Guid SubscriptionId, string ResourceGroup, int Rows);

/// <param name="NewestRecordId">The newest record of any kind.</param>
/// <param name="StartsAfterRecordId">
/// The newest record that is not its group's newest, or 0. One run records each group once, so going back by id from the
/// newest record, the latest run is every record after this one.
/// </param>
public sealed record InventoryLatestRun(int NewestRecordId, bool NewestIsRunning, int StartsAfterRecordId);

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

    Task<bool> AnySeenByScanOrLaterAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken);

    /// <summary>Deletes at once, not on save: call it inside <c>IUnitOfWork.ExecuteInTransactionAsync</c>.</summary>
    Task<int> DeleteNotSeenAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken);

    /// <summary>Every group that has rows, at most <see cref="InventoryItem.GroupsMaxCount"/>.</summary>
    Task<IReadOnlyList<InventoryGroupCount>> CountPerGroupAsync(CancellationToken cancellationToken);

    /// <summary>Deletes at once, not on save: call it inside <c>IUnitOfWork.ExecuteInTransactionAsync</c>.</summary>
    Task<int> DeleteGroupAsync(Guid subscriptionId, string resourceGroup, CancellationToken cancellationToken);
}

public interface IInventoryScanRepository
{
    void Add(InventoryScan scan);

    Task<InventoryScan?> GetForUpdateAsync(int inventoryScanId, CancellationToken cancellationToken);

    /// <summary>Removal records count: they also take part in which record is the group's newest.</summary>
    Task<bool> AnyNewerInGroupAsync(Guid subscriptionId, string resourceGroup, int inventoryScanId, CancellationToken cancellationToken);

    /// <summary>The newest read of Azure: removal records are skipped.</summary>
    Task<TResult?> GetLatestAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The groups whose newest record is a failed scan, in group order; at most one more than
    /// <see cref="InventoryScan.LatestPerGroupMaxCount"/>, so the caller knows when the list is cut.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListLatestFailedPerGroupAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// One page of the groups whose newest record is a failed or running scan, in scan Id order after
    /// <paramref name="afterInventoryScanId"/>; at most <see cref="InventoryScan.LatestPerGroupMaxCount"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListLatestNotCompletedPerGroupAsync<TResult>(int afterInventoryScanId, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The records of the latest removal run that are still the newest of their group, in group order. The run is the
    /// time of the removal record with the highest id that deleted rows, newest of its group or not; the result is empty
    /// once every group of that run was scanned again. At most one more than <see cref="InventoryScan.LatestPerGroupMaxCount"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListLatestRemovalRunAsync<TResult>(Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>Null when there is no record at all.</summary>
    Task<InventoryLatestRun?> GetLatestRunAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The newest record of every group in one of the subscriptions with one of the names (any such pair, not only the
    /// ones the caller means), in group order; at most one more than <see cref="InventoryScan.LatestPerGroupMaxCount"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListLatestInGroupsAsync<TResult>(
        IReadOnlyCollection<Guid> subscriptionIds,
        IReadOnlyCollection<string> resourceGroups,
        Expression<Func<InventoryScan, TResult>> selector,
        CancellationToken cancellationToken);
}
