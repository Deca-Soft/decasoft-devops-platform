using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.Time.Testing;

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

    [TestMethod]
    public async Task AFailureCancelledAtItsSaveLeavesTheScanRunningAsTheRolledBackTransactionDoes()
    {
        using var cancel = new CancellationTokenSource();
        var store = new FakeInventoryStore { OnScanLoaded = cancel.Cancel };
        await SaveAsync(store, InventoryScan.Start(Subscription, "rg-a", Start));
        var scanId = store.Scans.Single().Id;

        await Assert.ThrowsAsync<OperationCanceledException>(() => Sync(store).FailAsync(scanId, 0, InventoryScan.ScanErrorCode, cancel.Token));

        Assert.AreEqual(InventoryScanStatus.Running, store.Scans.Single().Status);
    }

    [TestMethod]
    public async Task AStartCancelledAtItsSaveLeavesNoScanForALaterSave()
    {
        using var cancel = new CancellationTokenSource();
        var store = new FakeInventoryStore();
        store.BetweenReads = () =>
        {
            cancel.Cancel();
            return Task.CompletedTask;
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => Sync(store).StartAsync(ResourceGroupScope.Create(Subscription, "rg-a"), inventoryRunId: 1, cancel.Token));
        await store.SaveAsync(TestContext.CancellationToken);

        Assert.IsEmpty(store.Scans);
    }

    private static InventorySync Sync(FakeInventoryStore store) => new(store, store, store, store, store, store, new FakeTimeProvider(Start));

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
