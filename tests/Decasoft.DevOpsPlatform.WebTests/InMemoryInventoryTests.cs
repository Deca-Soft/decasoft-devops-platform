using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.WebTests;

// The fake answers as LatestScanReadsTests proves the SQL repository does; a drift here hides a bug from the page tests.
[TestClass]
public sealed class InMemoryInventoryTests
{
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Start = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnOlderRemovalRunDoesNotComeBackWhenEveryGroupOfTheLatestRunIsScannedAgain()
    {
        var inventory = new InMemoryInventory()
            .WithScan(InventoryScan.RecordRemoval(Subscription, "rg-older", 9, Start))
            .WithScan(InventoryScan.RecordRemoval(Subscription, "rg-back", 4, Start.AddHours(1)))
            .WithScan(Completed("rg-back", Start.AddHours(2)));

        var run = await inventory.ListLatestRemovalRunAsync(s => s.ResourceGroup, TestContext.CancellationToken);

        Assert.IsEmpty(run);
    }

    [TestMethod]
    public async Task TheNewestRemovalIsTheLatestRunEvenWhenTheClockWentBack()
    {
        var inventory = new InMemoryInventory()
            .WithScan(InventoryScan.RecordRemoval(Subscription, "rg-a", 4, Start.AddHours(2)))
            .WithScan(Completed("rg-a", Start.AddHours(3)))
            .WithScan(InventoryScan.RecordRemoval(Subscription, "rg-b", 2, Start.AddHours(1)));

        var run = await inventory.ListLatestRemovalRunAsync(s => s.ResourceGroup, TestContext.CancellationToken);

        Assert.AreEqual("rg-b", Assert.ContainsSingle(run));
    }

    private static InventoryScan Completed(string group, DateTimeOffset at)
    {
        var scan = InventoryScan.Start(Subscription, group, at);
        scan.Complete(1, 0, at);
        return scan;
    }
}
