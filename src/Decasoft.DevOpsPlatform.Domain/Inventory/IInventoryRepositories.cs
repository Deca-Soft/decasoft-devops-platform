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
/// <param name="IncludeHidden">Whether the rows of the types <see cref="ResourceTypes"/> hides are counted and listed.</param>
public sealed record InventoryItemFilter(string? ResourceGroup = null, string? Type = null, string? NameContains = null, bool IncludeHidden = false);

public sealed record InventoryGroupCount(Guid SubscriptionId, string ResourceGroup, int Rows);

public sealed record InventoryGroupKey(Guid SubscriptionId, string ResourceGroup);

public interface IInventoryItemRepository
{
    /// <summary>One page of the rows <paramref name="scope"/> sees, ordered by the sort plus Id so pages never skip or repeat rows.</summary>
    Task<IReadOnlyList<TResult>> ListPageAsync<TResult>(
        InventoryItemFilter filter,
        InventoryScope scope,
        PageRequest<InventoryItemSort> page,
        Expression<Func<InventoryItem, TResult>> selector,
        CancellationToken cancellationToken);

    Task<int> CountAsync(InventoryItemFilter filter, InventoryScope scope, CancellationToken cancellationToken);

    Task<IReadOnlyList<InventoryItem>> GetForUpdateByHashesAsync(IReadOnlyCollection<byte[]> resourceIdHashes, CancellationToken cancellationToken);

    void Add(InventoryItem item);

    Task<(int Total, int NotSeen)> CountForScanAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken);

    Task<bool> AnySeenByScanOrLaterAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken);

    /// <summary>The resource ID hashes of the rows <see cref="DeleteNotSeenAsync"/> would delete, in hash order; at most <paramref name="maxCount"/>.</summary>
    Task<IReadOnlyList<byte[]>> ListNotSeenHashesAsync(Guid subscriptionId, string resourceGroup, int scanId, int maxCount, CancellationToken cancellationToken);

    /// <summary>Deletes at once, not on save: call it inside <c>IUnitOfWork.ExecuteInTransactionAsync</c>.</summary>
    Task<int> DeleteNotSeenAsync(Guid subscriptionId, string resourceGroup, int scanId, CancellationToken cancellationToken);

    /// <summary>Every group that has rows, at most <see cref="InventoryItem.GroupsMaxCount"/>.</summary>
    Task<IReadOnlyList<InventoryGroupCount>> CountPerGroupAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The distinct resource types of the rows <paramref name="scope"/> sees, in type order, at most <see cref="InventoryItem.TypesMaxCount"/>;
    /// the hidden types only when <paramref name="includeHidden"/>, so they never take a visible type's place under the cap.
    /// </summary>
    Task<IReadOnlyList<string>> ListTypesAsync(InventoryScope scope, bool includeHidden, CancellationToken cancellationToken);

    /// <summary>Deletes at once, not on save: call it inside <c>IUnitOfWork.ExecuteInTransactionAsync</c>.</summary>
    Task<int> DeleteGroupAsync(Guid subscriptionId, string resourceGroup, CancellationToken cancellationToken);
}

public interface IInventoryScanRepository
{
    void Add(InventoryScan scan);

    Task<InventoryScan?> GetForUpdateAsync(int inventoryScanId, CancellationToken cancellationToken);

    /// <summary>Removal records count: they also take part in which record is the group's newest.</summary>
    Task<bool> AnyNewerInGroupAsync(Guid subscriptionId, string resourceGroup, int inventoryScanId, CancellationToken cancellationToken);

    /// <summary>The newest read of Azure in a group <paramref name="scope"/> sees, by start time then Id: removal records are skipped.</summary>
    Task<TResult?> GetLatestAsync<TResult>(InventoryScope scope, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The groups <paramref name="scope"/> sees whose newest record is a failed scan, in group, subscription and Id order; at
    /// most one more than <see cref="InventoryScan.LatestPerGroupMaxCount"/>, so the caller knows when the list is cut.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListLatestFailedPerGroupAsync<TResult>(InventoryScope scope, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken);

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

    /// <summary>The removal records of run <paramref name="inventoryRunId"/>, in Id order; at most <see cref="InventoryItem.GroupsMaxCount"/>.</summary>
    Task<IReadOnlyList<TResult>> ListRemovalsInRunAsync<TResult>(int inventoryRunId, Expression<Func<InventoryScan, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>The newest record of each of the groups that has one; at most <see cref="InventoryScan.LatestPerGroupMaxCount"/> groups.</summary>
    Task<IReadOnlyList<TResult>> ListLatestInGroupsAsync<TResult>(
        IReadOnlyCollection<InventoryGroupKey> groups,
        Expression<Func<InventoryScan, TResult>> selector,
        CancellationToken cancellationToken);

    /// <summary>
    /// Those of <paramref name="groups"/> (at most <see cref="InventoryScan.LatestPerGroupMaxCount"/>) whose newest completed
    /// record is a scan, not a removal: read from Azure since they last joined the inventory. In the order given.
    /// </summary>
    Task<IReadOnlyList<InventoryGroupKey>> ListScannedAmongAsync(IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes at once, not on save, the lowest ids up to <paramref name="maxCount"/> among the records started before
    /// <paramref name="startedBeforeUtc"/> that no read uses any more. Always kept: each group's newest record, the newest
    /// removal that deleted rows, the newest scan, every record of <paramref name="latestFinishedRunId"/> or a later run
    /// (all records of a run when no run has finished), and every record an inventory row's last scan id names.
    /// </summary>
    Task<int> DeleteExpiredAsync(DateTimeOffset startedBeforeUtc, int? latestFinishedRunId, int maxCount, CancellationToken cancellationToken);
}

public interface IInventoryRemovalRefusalRepository
{
    void Add(InventoryRemovalRefusal refusal);

    Task<InventoryRemovalRefusal?> GetForUpdateAsync(int inventoryRemovalRefusalId, CancellationToken cancellationToken);

    /// <summary><paramref name="subscriptionId"/> and <paramref name="resourceGroup"/> are null for the unconfigured groups.</summary>
    Task<InventoryRemovalRefusal?> GetForUpdateByTargetAsync(InventoryRemovalGuard guard, Guid? subscriptionId, string? resourceGroup, CancellationToken cancellationToken);

    /// <summary>
    /// The refusals waiting for an Admin or approved, in guard and group order; at most one more than
    /// <see cref="InventoryScan.LatestPerGroupMaxCount"/>, so the caller knows when the list is cut.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListOpenAsync<TResult>(Expression<Func<InventoryRemovalRefusal, TResult>> selector, CancellationToken cancellationToken);
}

public interface IInventoryRunRepository
{
    void Add(InventoryRun run);

    Task<InventoryRun?> GetForUpdateAsync(int inventoryRunId, CancellationToken cancellationToken);

    Task<InventoryRun?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken);

    Task<TResult?> GetLatestFinishedAsync<TResult>(Expression<Func<InventoryRun, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>The highest run id, finished or not; 0 when there is no run.</summary>
    Task<int> GetLatestIdAsync(CancellationToken cancellationToken);

    Task<bool> AnyBetweenAsync(int afterInventoryRunId, int beforeInventoryRunId, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes at once, not on save, the lowest ids up to <paramref name="maxCount"/> among the runs older than
    /// <paramref name="latestFinishedRunId"/> that finished before <paramref name="finishedBeforeUtc"/> and that no scan or
    /// removal record names.
    /// </summary>
    Task<int> DeleteExpiredAsync(DateTimeOffset finishedBeforeUtc, int latestFinishedRunId, int maxCount, CancellationToken cancellationToken);
}
