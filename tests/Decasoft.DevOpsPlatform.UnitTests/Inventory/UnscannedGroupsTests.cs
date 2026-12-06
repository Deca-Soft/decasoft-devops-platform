using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

// Runs go through the real coordinator, so the records are the ones a failure really leaves behind. With one resource
// per group, a run of n groups saves 3n + 3 times: the run's start, start, batch and completion per group, the removal
// step and the run's finish.
[TestClass]
public sealed class UnscannedGroupsTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherSubscription = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly ResourceGroupScope GroupA = ResourceGroupScope.Create(Subscription, "rg-a");
    private static readonly ResourceGroupScope GroupB = ResourceGroupScope.Create(Subscription, "rg-b");
    private static readonly ResourceGroupScope GroupC = ResourceGroupScope.Create(Subscription, "rg-c");
    private static readonly FakeGroupsInventoryReader Healthy = new(new Dictionary<string, int> { ["rg-a"] = 1, ["rg-b"] = 1, ["rg-c"] = 1 });

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero));

    [TestMethod]
    public async Task TheLastGroupOfARunFailingToStartShowsAsNotScannedWithTheDateOfItsData()
    {
        var store = new FakeInventoryStore { FailOnSave = SavesPerRun(2) + 1 + 3 + 1 };
        await RunAsync(store, GroupA, GroupB);
        await RunAsync(store, GroupA, GroupB);

        var (scanLine, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual("Read from Azure Resource Graph · last scan Dec 5, 14:00 UTC", scanLine);
        Assert.AreEqual("rg-b couldn't be scanned in the latest run; the list shows its data from Dec 5, 08:00 UTC.", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public async Task TheOnlyConfiguredGroupFailingToStartShowsAsNotScanned()
    {
        var store = new FakeInventoryStore { FailOnSave = SavesPerRun(1) + 1 + 1 };
        await RunAsync(store, GroupA);
        await RunAsync(store, GroupA);

        var (scanLine, lines) = await DescribeAsync(store, GroupA);

        Assert.AreEqual("Read from Azure Resource Graph · last scan Dec 5, 08:00 UTC", scanLine);
        Assert.AreEqual("rg-a couldn't be scanned in the latest run; the list shows its data from Dec 5, 08:00 UTC.", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public async Task AScanThatCouldNotBeMarkedFailedShowsAsNeverFinishedOnceItsRunFinished()
    {
        // In the second run, rg-a starts and its read fails; marking it Failed is the save after the start.
        var store = new FakeInventoryStore { FailOnSave = SavesPerRun(2) + 1 + 1 + 1 };
        await RunAsync(store, GroupA, GroupB);
        await RunAsync(store, Healthy with { Failing = new HashSet<string> { "rg-a" } }, GroupA, GroupB);

        var (_, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual(InventoryScanStatus.Running, store.Scans.Last(s => s.ResourceGroup == "rg-a").Status, "The scan stayed Running.");
        Assert.AreEqual(
            "rg-a couldn't be scanned: its scan started at Dec 5, 14:00 UTC never finished; the list shows its data from then or earlier.",
            Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public async Task TheLastScanOfARunThatCouldNotBeMarkedFailedShowsAsNeverFinishedInTheScanLine()
    {
        // In the second run, rg-b, the last group, starts after rg-a's three saves; its read fails and marking it Failed fails.
        var store = new FakeInventoryStore { FailOnSave = SavesPerRun(2) + 1 + 3 + 1 + 1 };
        await RunAsync(store, GroupA, GroupB);
        await RunAsync(store, Healthy with { Failing = new HashSet<string> { "rg-b" } }, GroupA, GroupB);

        var (scanLine, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual(InventoryScanStatus.Running, store.Scans.Last(s => s.ResourceGroup == "rg-b").Status, "The scan stayed Running.");
        Assert.AreEqual("The last scan of rg-b started at Dec 5, 14:00 UTC and never finished; the list shows its data from then or earlier.", scanLine);
        Assert.IsEmpty(lines, "The scan line already names rg-b.");
    }

    [TestMethod]
    public async Task AGroupScanningInTheCurrentRunShowsAsScanningAndTheGroupsNotReachedYetShowNothing()
    {
        var store = new FakeInventoryStore();
        await RunAsync(store, GroupA, GroupB);
        await StartRunAsync(store, GroupA);

        var (scanLine, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual("Scanning rg-a since Dec 5, 14:00 UTC…", scanLine);
        Assert.IsEmpty(lines, "rg-b keeps the finished run's scan until the run in progress reaches it.");
    }

    [TestMethod]
    public async Task AReorderedConfigurationDoesNotShowAGroupTheRunInProgressHasNotReached()
    {
        var store = new FakeInventoryStore();
        await RunAsync(store, GroupA, GroupB, GroupC);
        var (sync, run) = await StartRunAsync(store);
        foreach (var group in new[] { GroupC, GroupB })
        {
            var scanId = await sync.StartAsync(group, run, CancellationToken.None);
            await sync.CompleteAsync(scanId, group, 1, CancellationToken.None);
        }

        var (_, lines) = await DescribeAsync(store, GroupC, GroupB, GroupA);

        Assert.IsEmpty(lines, "rg-a comes last in the new order; the run hasn't reached it yet.");
    }

    [TestMethod]
    public async Task AnInterruptedRunDoesNotMakeTheNextRunsPendingGroupsLookMissed()
    {
        var store = new FakeInventoryStore();
        await RunAsync(store, GroupA, GroupB);
        await StartRunAsync(store, GroupA);
        await StartRunAsync(store, GroupA);

        var (scanLine, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual("Scanning rg-a since Dec 5, 20:00 UTC…", scanLine);
        Assert.IsEmpty(lines, "The interrupted run never finished, so the first run is still the one judged, and it scanned both.");
    }

    [TestMethod]
    public async Task ARunFinishingBetweenThePagesReadsMakesNoGroupLookMissed()
    {
        var store = new FakeInventoryStore { FailOnSave = SavesPerRun(2) + 1 + 3 + 1 };
        await RunAsync(store, GroupA, GroupB);
        await RunAsync(store, GroupA, GroupB);
        store.BetweenReads = () => RunAsync(store, GroupA, GroupB);

        var (_, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.IsEmpty(lines, "rg-b missed the second run, but the third scanned it before the page read its records.");
    }

    [TestMethod]
    public async Task AScanStartingBetweenThePagesReadsIsNotTakenForAStuckOne()
    {
        var store = new FakeInventoryStore { FailOnSave = SavesPerRun(2) + 1 + 3 + 1 };
        await RunAsync(store, GroupA, GroupB);
        await RunAsync(store, GroupA, GroupB);
        store.BetweenReads = () => StartRunAsync(store, GroupA);

        var (_, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual(
            "rg-b couldn't be scanned in the latest run; the list shows its data from Dec 5, 08:00 UTC.",
            Assert.ContainsSingle(lines),
            "rg-a's new scan belongs to the run in progress.");
    }

    [TestMethod]
    public async Task AConfiguredGroupWithNoScanShowsThatItHasNotBeenScannedOnceARunFinished()
    {
        var store = new FakeInventoryStore();
        await RunAsync(store, GroupA);

        var (_, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual("rg-b hasn't been scanned yet; the list has no data for it.", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public async Task NothingShowsBeforeTheFirstRunFinishes()
    {
        var store = new FakeInventoryStore();
        await StartRunAsync(store, GroupA);

        var (_, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.IsEmpty(lines);
    }

    [TestMethod]
    public async Task AGroupRemovedAndConfiguredAgainShowsThatItHasNoDataWhenItsStartFails()
    {
        // The third run's start, rg-a's three saves, then rg-b's start.
        var store = new FakeInventoryStore { FailOnSave = SavesPerRun(2) + SavesPerRun(1) + 1 + 3 + 1 };
        await RunAsync(store, GroupA, GroupB);
        await RunAsync(store, GroupA);
        await RunAsync(store, GroupA, GroupB);

        var (_, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual(InventoryScanKind.Removal, store.Scans.Last(s => s.ResourceGroup == "rg-b").Kind);
        Assert.AreEqual("rg-b hasn't been scanned yet; the list has no data for it.", Assert.ContainsSingle(lines), "Its rows were removed, so no older date applies.");
    }

    [TestMethod]
    public async Task AGroupWhoseNewestScanFailedIsShownOnlyByTheFailedLine()
    {
        var store = new FakeInventoryStore();
        await RunAsync(store, GroupA, GroupB);
        await RunAsync(store, Healthy with { Failing = new HashSet<string> { "rg-a" } }, GroupA, GroupB);

        var (_, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.AreEqual("The last scan of rg-a failed at Dec 5, 14:00 UTC; the list shows the previous data.", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public async Task NothingShowsWhenEveryGroupWasScannedInTheLatestRun()
    {
        var store = new FakeInventoryStore();
        await RunAsync(store, GroupA, GroupB);
        await RunAsync(store, GroupA, GroupB);

        var (_, lines) = await DescribeAsync(store, GroupA, GroupB);

        Assert.IsEmpty(lines);
    }

    [TestMethod]
    public async Task AGroupMovedToAnotherSubscriptionIsJudgedByItsOwnScansOnly()
    {
        var movedA = ResourceGroupScope.Create(OtherSubscription, "RG-A");
        var store = new FakeInventoryStore();
        await RunAsync(store, GroupA, GroupB);
        await RunAsync(store, movedA, GroupB);

        var (_, lines) = await DescribeAsync(store, movedA, GroupB);

        Assert.IsEmpty(lines, "rg-a of the first subscription is no longer configured; its old scan is not the moved group's.");
    }

    [TestMethod]
    public async Task AGroupNameNotScannedInTwoSubscriptionsNamesEachSubscription()
    {
        var other = ResourceGroupScope.Create(OtherSubscription, "RG-A");
        var store = new FakeInventoryStore();
        await RunAsync(store, GroupB);

        var (_, lines) = await DescribeAsync(store, GroupA, other, GroupB);

        Assert.HasCount(2, lines);
        Assert.AreEqual("rg-a (subscription 11111111-1111-1111-1111-111111111111) hasn't been scanned yet; the list has no data for it.", lines[0]);
        Assert.AreEqual("RG-A (subscription 22222222-2222-2222-2222-222222222222) hasn't been scanned yet; the list has no data for it.", lines[1]);
    }

    [TestMethod]
    public async Task AsManyConfiguredGroupsAsTheCapAreCheckedWithoutACutLineEvenWithTheSameNamesInAnotherSubscription()
    {
        var names = Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount).Select(n => $"rg-{n:D3}").ToList();
        var store = new FakeInventoryStore();
        await RunAsync(store, [.. names.Select(n => ResourceGroupScope.Create(Subscription, n))]);
        ResourceGroupScope[] moved = [.. names.Take(99).Select(n => ResourceGroupScope.Create(OtherSubscription, n)), ResourceGroupScope.Create(Subscription, "rg-zzz")];
        await RunAsync(store, moved);

        var (_, lines) = await DescribeAsync(store, moved);

        Assert.IsEmpty(lines);
    }

    [TestMethod]
    public async Task MoreConfiguredGroupsThanTheCapSaySoOnce()
    {
        ResourceGroupScope[] groups = [.. Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount + 1).Select(n => ResourceGroupScope.Create(Subscription, $"rg-{n:D3}"))];
        var store = new FakeInventoryStore();
        await RunAsync(store, groups);

        var (_, lines) = await DescribeAsync(store, groups);

        Assert.AreEqual("Only the first 100 configured resource groups are checked for a scan the latest run missed.", Assert.ContainsSingle(lines));
    }

    private static int SavesPerRun(int groups) => (3 * groups) + 3;

    private Task RunAsync(FakeInventoryStore store, params ResourceGroupScope[] groups) => RunAsync(store, Healthy, groups);

    // Each run starts one interval after the previous one.
    private async Task RunAsync(FakeInventoryStore store, IInventoryReader reader, params ResourceGroupScope[] groups)
    {
        if (store.Runs.Count > 0)
        {
            _time.Advance(Interval);
        }

        var coordinator = new InventorySyncCoordinator(
            new FakeOperationRunner(new InventorySync(store, store, store, store, store, store, _time), new InventoryScanner(reader), new InventoryRuns(store, store, _time), new InventoryRetention(store, store, _time), TestLeases.For(_time)),
            _time,
            NullLogger<InventorySyncCoordinator>.Instance);
        await coordinator.RunAsync(groups, TimeSpan.FromDays(30), TestLeases.Timing, CancellationToken.None);
    }

    // A run the job started and hasn't finished: still in progress, or cut off when the host stopped.
    private async Task<(InventorySync Sync, int InventoryRunId)> StartRunAsync(FakeInventoryStore store, params ResourceGroupScope[] scanning)
    {
        if (store.Runs.Count > 0)
        {
            _time.Advance(Interval);
        }

        var run = await new InventoryRuns(store, store, _time).StartAsync(Guid.NewGuid(), CancellationToken.None);
        var sync = new InventorySync(store, store, store, store, store, store, _time);
        foreach (var group in scanning)
        {
            await sync.StartAsync(group, run.InventoryRunId, CancellationToken.None);
        }

        return (sync, run.InventoryRunId);
    }

    private static async Task<(string ScanLine, IReadOnlyList<string> Lines)> DescribeAsync(FakeInventoryStore store, params ResourceGroupScope[] configured)
    {
        var authorizer = new RoleAuthorizer(new FakeCurrentUser(AppRoles.Viewer));
        var queries = new InventoryQueries(store, store, authorizer);
        var requests = new InventoryScanRequests(new ConfiguredTrigger(configured), store, store, authorizer, new ReadsOnlyGuard());
        var latest = await queries.GetLatestScanAsync(CancellationToken.None);
        var failed = await queries.ListLatestFailedScanPerGroupAsync(CancellationToken.None);
        var unscanned = await requests.ListUnscannedGroupsAsync(CancellationToken.None);
        return (InventoryViewModelMapper.DescribeScan(latest, unscanned, isConfigured: true),
            InventoryViewModelMapper.DescribeOtherFailedGroups(latest, failed, unscanned, isConfigured: true));
    }

    private sealed class ConfiguredTrigger(IReadOnlyList<ResourceGroupScope> configured) : IInventorySyncTrigger
    {
        public bool IsConfigured => configured.Count > 0;

        public IReadOnlyList<ResourceGroupScope> ConfiguredGroups => configured;

        public void RequestScan() => throw new NotSupportedException();
    }

    private sealed class ReadsOnlyGuard : IActionGuard
    {
        public Task DemandAsync(AppAction action, CancellationToken cancellationToken) => throw new NotSupportedException("These tests only read.");
    }
}
