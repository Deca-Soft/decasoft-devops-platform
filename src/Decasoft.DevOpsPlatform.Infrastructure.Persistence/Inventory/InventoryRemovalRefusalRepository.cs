using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Inventory;

internal sealed class InventoryRemovalRefusalRepository(PlatformDbContext db) : IInventoryRemovalRefusalRepository
{
    public void Add(InventoryRemovalRefusal refusal) => db.Set<InventoryRemovalRefusal>().Add(refusal);

    public Task<InventoryRemovalRefusal?> GetForUpdateAsync(int inventoryRemovalRefusalId, CancellationToken cancellationToken) =>
        db.Set<InventoryRemovalRefusal>().AsTracking().FirstOrDefaultAsync(r => r.Id == inventoryRemovalRefusalId, cancellationToken);

    public Task<InventoryRemovalRefusal?> GetForUpdateByTargetAsync(InventoryRemovalGuard guard, Guid? subscriptionId, string? resourceGroup, CancellationToken cancellationToken) =>
        db.Set<InventoryRemovalRefusal>().AsTracking()
            .FirstOrDefaultAsync(r => r.Guard == guard && r.SubscriptionId == subscriptionId && r.ResourceGroupKey == (resourceGroup == null ? null : ResourceGroupNames.KeyOf(resourceGroup)), cancellationToken);

    public async Task<IReadOnlyList<TResult>> ListOpenAsync<TResult>(Expression<Func<InventoryRemovalRefusal, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<InventoryRemovalRefusal>()
            .Where(r => r.Status == InventoryRemovalRefusalStatus.Refused || r.Status == InventoryRemovalRefusalStatus.Approved)
            .OrderBy(r => r.Guard).ThenBy(r => r.ResourceGroup).ThenBy(r => r.SubscriptionId).ThenBy(r => r.Id)
            .Take(InventoryScan.LatestPerGroupMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
