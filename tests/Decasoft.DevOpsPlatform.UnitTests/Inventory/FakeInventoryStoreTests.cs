using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

// The fake answers as LatestScanReadsTests proves the SQL repository does; a drift here hides a bug from the unit tests.
[TestClass]
public sealed class FakeInventoryStoreTests
{
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Start = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnOlderRemovalRunDoesNotComeBackWhenEveryGroupOfTheLatestRunIsScannedAgain()
    {
        var store = new FakeInventoryStore();
        await SaveAsync(store, InventoryScan.RecordRemoval(Subscription, "rg-older", 9, Start));
        await SaveAsync(store, InventoryScan.RecordRemoval(Subscription, "rg-back", 4, Start.AddHours(1)));
        await SaveAsync(store, Completed("rg-back", Start.AddHours(2)));

        var run = await store.ListLatestRemovalRunAsync(s => s.ResourceGroup, TestContext.CancellationToken);

        Assert.IsEmpty(run);
    }

    [TestMethod]
    public async Task TheNewestRemovalByIdIsTheLatestRunEvenWhenTheClockWentBack()
    {
        var store = new FakeInventoryStore();
        await SaveAsync(store, InventoryScan.RecordRemoval(Subscription, "rg-a", 4, Start.AddHours(2)));
        await SaveAsync(store, Completed("rg-a", Start.AddHours(3)));
        await SaveAsync(store, InventoryScan.RecordRemoval(Subscription, "rg-b", 2, Start.AddHours(1)));

        var run = await store.ListLatestRemovalRunAsync(s => s.ResourceGroup, TestContext.CancellationToken);

        Assert.AreEqual("rg-b", Assert.ContainsSingle(run));
    }

    private static InventoryScan Completed(string group, DateTimeOffset at)
    {
        var scan = InventoryScan.Start(Subscription, group, at);
        scan.Complete(1, 0, at);
        return scan;
    }

    private async Task SaveAsync(FakeInventoryStore store, InventoryScan scan)
    {
        store.Add(scan);
        await store.SaveAsync(TestContext.CancellationToken);
    }
}
