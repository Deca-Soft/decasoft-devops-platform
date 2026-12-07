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

    [TestMethod]
    public async Task AGroupCountsAsScannedOnlyWhileItsNewestCompletedRecordIsAScan()
    {
        var failed = InventoryScan.Start(Subscription, "rg-failed-after", Start.AddHours(1));
        failed.Fail(0, InventoryScan.ScanErrorCode, Start.AddHours(1));
        var inventory = new InMemoryInventory()
            .WithScan(Completed("rg-failed-after", Start))
            .WithScan(failed)
            .WithScan(Completed("rg-removed", Start))
            .WithScan(InventoryScan.RecordRemoval(Subscription, "rg-removed", 3, Start.AddHours(1)))
            .WithScan(InventoryScan.RecordRemoval(Subscription, "rg-back", 3, Start))
            .WithScan(Completed("RG-BACK", Start.AddHours(1)));
        InventoryGroupKey[] groups = [new(Subscription, "rg-back"), new(Subscription, "rg-failed-after"), new(Subscription, "rg-never"), new(Subscription, "rg-removed")];

        var scanned = await inventory.ListScannedAmongAsync(groups, TestContext.CancellationToken);

        Assert.AreEqual("rg-back;rg-failed-after", string.Join(';', scanned.Select(g => g.ResourceGroup)));
    }

    private static InventoryScan Completed(string group, DateTimeOffset at)
    {
        var scan = InventoryScan.Start(Subscription, group, at);
        scan.Complete(1, 0, at);
        return scan;
    }
}
