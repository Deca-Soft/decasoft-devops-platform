using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

// A row whose key an older rule wrote gets the current key the next time the sync or the guard writes it.
[TestClass]
public sealed class GroupKeyHealingTests
{
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset At = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    [DataRow(2, DisplayName = "A newer scan")]
    [DataRow(1, DisplayName = "An older scan, which changes nothing else")]
    public void AnItemSeenAgainGetsTheCurrentKey(int scanId)
    {
        var item = InventoryItem.Create($"/subscriptions/{Subscription}/resourceGroups/rg-ı/providers/Microsoft.Web/sites/app", Subscription, "rg-ı", "app", "Microsoft.Web/sites", "westeurope", "{}", scanId: 2, At);
        Stale(item, "RG-I");

        item.Refresh("app", "Microsoft.Web/sites", "westeurope", "{}", scanId, At);

        Assert.AreEqual(ResourceGroupNames.KeyOf("rg-ı"), item.ResourceGroupKey);
    }

    [TestMethod]
    public void ARefusalRefusedAgainGetsTheCurrentKey()
    {
        var hash = InventoryRemovalRefusal.HashRows([InventoryItem.HashResourceId("/gone")]);
        var refusal = InventoryRemovalRefusal.ForGroupScan(Guid.NewGuid(), Subscription, "rg-ı", 10, 6, hash, inventoryRunId: 1, At);
        Stale(refusal, "RG-I");

        refusal.Refuse(InventoryRemovalRefusalReason.Implausible, 10, 6, hash, removedGroups: null, inventoryRunId: 2, At);

        Assert.AreEqual(ResourceGroupNames.KeyOf("rg-ı"), refusal.ResourceGroupKey);
    }

    private static void Stale(object entity, string key) =>
        entity.GetType().GetProperty("ResourceGroupKey")!.SetValue(entity, key);
}
