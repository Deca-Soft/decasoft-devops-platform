using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;
using Microsoft.Extensions.Logging.Abstractions;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

// Runs go through the real coordinator, so the records are the ones a failure really leaves behind.
[TestClass]
public sealed class UnscannedGroupsTests
{
    private static readonly DateTimeOffset FirstRun = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SecondRun = FirstRun.AddHours(6);
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly ResourceGroupScope GroupA = ResourceGroupScope.Create(Subscription, "rg-a");
    private static readonly ResourceGroupScope GroupB = ResourceGroupScope.Create(Subscription, "rg-b");
    private static readonly FakeGroupsInventoryReader Healthy = new(new Dictionary<string, int> { ["rg-a"] = 1, ["rg-b"] = 1 });

    [TestMethod]
    public async Task AGroupWhoseScanCouldNotStartInTheLatestRunShowsAsNotScannedWithTheDateOfItsData()
    {
        // Saves: 1-6 are the first run (start, batch, complete per group); 7 starts rg-a's second scan.
        var store = new FakeInventoryStore { FailOnSave = 7 };
        await Coordinator(store, Healthy, FirstRun).SyncAsync([GroupA, GroupB], CancellationToken.None);
        await Coordinator(store, Healthy, SecondRun).SyncAsync([GroupA, GroupB], CancellationToken.None);

        var (scanLine, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual("Read from Azure Resource Graph · last scan Dec 5, 14:00 UTC", scanLine);
        Assert.AreEqual("rg-a couldn't be scanned in the latest run; the list shows its data from Dec 5, 08:00 UTC.", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public async Task AGroupWhoseScanCouldNotBeMarkedFailedShowsAsNotScanned()
    {
        // Saves: 1-6 are the first run; 7 starts rg-a's second scan, which fails, and 8 marks it Failed.
        var store = new FakeInventoryStore { FailOnSave = 8 };
        await Coordinator(store, Healthy, FirstRun).SyncAsync([GroupA, GroupB], CancellationToken.None);
        var failingA = Healthy with { Failing = new HashSet<string> { "rg-a" } };
        await Coordinator(store, failingA, SecondRun).SyncAsync([GroupA, GroupB], CancellationToken.None);

        var (_, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual(InventoryScanStatus.Running, store.Scans.Last(s => s.ResourceGroup == "rg-a").Status, "The scan stayed Running.");
        Assert.AreEqual(
            "rg-a couldn't be scanned: its scan started at Dec 5, 14:00 UTC never finished; the list shows its data from then or earlier.",
            Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public async Task AGroupScanningInTheCurrentRunShowsAsScanningAndTheGroupsNotReachedYetShowNothing()
    {
        var store = new FakeInventoryStore();
        await Coordinator(store, Healthy, FirstRun).SyncAsync([GroupA, GroupB], CancellationToken.None);
        await new InventorySync(store, store, store, new FixedTime(SecondRun)).StartAsync(GroupA, CancellationToken.None);

        var (scanLine, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual("Scanning rg-a since Dec 5, 14:00 UTC…", scanLine);
        Assert.IsEmpty(lines, "rg-b keeps the previous run's scan until the run reaches it.");
    }

    [TestMethod]
    public async Task AConfiguredGroupWithNoScanShowsOnceNoScanIsRunning()
    {
        var store = new FakeInventoryStore();
        await Coordinator(store, Healthy, FirstRun).SyncAsync([GroupA], CancellationToken.None);

        var (_, finished) = await DescribeAsync(store, GroupA, GroupB);
        await new InventorySync(store, store, store, new FixedTime(SecondRun)).StartAsync(GroupA, CancellationToken.None);
        var (_, running) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual("rg-b couldn't be scanned yet; the list has no data for it.", Assert.ContainsSingle(finished));
        Assert.IsEmpty(running, "The run in progress may still reach rg-b.");
    }

    [TestMethod]
    public async Task AGroupWhoseNewestScanFailedIsShownOnlyByTheFailedLine()
    {
        // Saves: 1-6 are the first run; 7 starts rg-a's second scan and 8 marks it Failed; 9 fails to start rg-a's third.
        var store = new FakeInventoryStore { FailOnSave = 9 };
        await Coordinator(store, Healthy, FirstRun).SyncAsync([GroupA, GroupB], CancellationToken.None);
        await Coordinator(store, Healthy with { Failing = new HashSet<string> { "rg-a" } }, SecondRun).SyncAsync([GroupA], CancellationToken.None);
        await Coordinator(store, Healthy, SecondRun.AddHours(6)).SyncAsync([GroupA, GroupB], CancellationToken.None);

        var (_, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual("The last scan of rg-a failed at Dec 5, 14:00 UTC; the list shows the previous data.", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public async Task NothingShowsWhenEveryGroupWasScannedInTheLatestRun()
    {
        var store = new FakeInventoryStore();
        await Coordinator(store, Healthy, FirstRun).SyncAsync([GroupA, GroupB], CancellationToken.None);
        await Coordinator(store, Healthy, SecondRun).SyncAsync([GroupA, GroupB], CancellationToken.None);

        var (_, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.IsEmpty(lines);
    }

    [TestMethod]
    public async Task AGroupNameMissedInTwoSubscriptionsNamesEachSubscription()
    {
        var other = ResourceGroupScope.Create(Guid.Parse("22222222-2222-2222-2222-222222222222"), "RG-A");
        var store = new FakeInventoryStore();
        await Coordinator(store, Healthy, FirstRun).SyncAsync([GroupA, other, GroupB], CancellationToken.None);
        await Coordinator(store, Healthy, SecondRun).SyncAsync([GroupB], CancellationToken.None);
        await Coordinator(store, Healthy, SecondRun.AddHours(6)).SyncAsync([GroupB], CancellationToken.None);

        var (_, lines) = await DescribeAsync(store, GroupA, other, GroupB);

        Assert.HasCount(2, lines);
        Assert.AreEqual("rg-a (subscription 11111111-1111-1111-1111-111111111111) couldn't be scanned in the latest run; the list shows its data from Dec 5, 08:00 UTC.", lines[0]);
        Assert.AreEqual("RG-A (subscription 22222222-2222-2222-2222-222222222222) couldn't be scanned in the latest run; the list shows its data from Dec 5, 08:00 UTC.", lines[1]);
    }

    [TestMethod]
    public async Task AGroupNoLongerConfiguredIsNotListed()
    {
        var store = new FakeInventoryStore();
        await Coordinator(store, Healthy, FirstRun).SyncAsync([GroupA, GroupB], CancellationToken.None);
        await Coordinator(store, Healthy, SecondRun).SyncAsync([GroupA], CancellationToken.None);
        await Coordinator(store, Healthy, SecondRun.AddHours(6)).SyncAsync([GroupA], CancellationToken.None);

        var (_, lines) = await DescribeAsync(store, GroupA);

        Assert.IsEmpty(lines);
    }

    private static async Task<(string ScanLine, IReadOnlyList<string> Lines)> DescribeAsync(FakeInventoryStore store, params ResourceGroupScope[] configured)
    {
        var authorizer = new RoleAuthorizer(new FakeCurrentUser(AppRoles.Viewer));
        var queries = new InventoryQueries(store, store, authorizer);
        var requests = new InventoryScanRequests(new ConfiguredTrigger(configured), store, authorizer);
        var latest = await queries.GetLatestScanAsync(CancellationToken.None);
        var failed = await queries.ListLatestFailedScanPerGroupAsync(CancellationToken.None);
        var unscanned = await requests.ListUnscannedGroupsAsync(CancellationToken.None);
        return (InventoryViewModelMapper.DescribeScan(latest, isConfigured: true),
            InventoryViewModelMapper.DescribeOtherFailedGroups(latest, failed, unscanned, isConfigured: true));
    }

    private static InventorySyncCoordinator Coordinator(FakeInventoryStore store, IInventoryReader reader, DateTimeOffset now)
    {
        var sync = new InventorySync(store, store, store, new FixedTime(now));
        return new InventorySyncCoordinator(new FakeOperationRunner(sync, new InventoryScanner(reader)), NullLogger<InventorySyncCoordinator>.Instance);
    }

    private sealed class ConfiguredTrigger(IReadOnlyList<ResourceGroupScope> configured) : IInventorySyncTrigger
    {
        public bool IsConfigured => configured.Count > 0;

        public IReadOnlyList<ResourceGroupScope> ConfiguredGroups => configured;

        public void RequestScan() => throw new NotSupportedException();
    }
}
