using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class UnconfiguredGroupRemovalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly ResourceGroupScope GroupA = ResourceGroupScope.Create(Subscription, "rg-a");
    private static readonly ResourceGroupScope GroupB = ResourceGroupScope.Create(Subscription, "rg-b");

    [TestMethod]
    public async Task AGroupRemovedFromTheConfigurationLosesItsRowsAndItsFailedScanLine()
    {
        var store = new FakeInventoryStore();
        var azure = Azure(("rg-a", 2), ("rg-b", 2));
        await RunAsync(store, azure, [GroupA, GroupB]);
        await RunAsync(store, azure with { Failing = new HashSet<string> { "rg-b" } }, [GroupA, GroupB]);
        Assert.HasCount(1, await FailedLinesAsync(store), "Arranged: rg-b's last scan failed.");
        var rowsOfA = RowsOf(store, "rg-a");
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await RunAsync(store, azure, [GroupA], logger);

        Assert.IsFalse(store.Items.Any(i => i.ResourceGroup == "rg-b"), "rg-b's rows are deleted.");
        Assert.AreEqual(rowsOfA, RowsOf(store, "rg-a"), "rg-a keeps its rows.");
        Assert.IsEmpty(await FailedLinesAsync(store), "rg-b's failed scan no longer shows.");
        var record = store.Scans.Where(s => s.ResourceGroup == "rg-b").MaxBy(s => s.Id)!;
        Assert.AreEqual(InventoryScanKind.Removal, record.Kind);
        Assert.AreEqual(InventoryScanStatus.Completed, record.Status);
        Assert.AreEqual(2, record.ItemsRemoved, "The removal is recorded with what it deleted.");
        var entry = Assert.ContainsSingle(logger.Entries);
        Assert.AreEqual("rg-b", Value(entry, "ResourceGroup"));
        Assert.AreEqual(2, Value(entry, "Count"));
    }

    [TestMethod]
    public async Task RunningTheJobAgainAfterARemovalChangesNothingMore()
    {
        var store = new FakeInventoryStore();
        var azure = Azure(("rg-a", 2), ("rg-b", 2));
        await RunAsync(store, azure, [GroupA, GroupB]);
        await RunAsync(store, azure, [GroupA]);
        var scansOfB = store.Scans.Count(s => s.ResourceGroup == "rg-b");
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await RunAsync(store, azure, [GroupA], logger);

        Assert.AreEqual(scansOfB, store.Scans.Count(s => s.ResourceGroup == "rg-b"), "No second removal record.");
        Assert.HasCount(2, store.Items);
        Assert.IsEmpty(logger.Entries);
    }

    [TestMethod]
    public async Task TheRemovalRepeatedInTheSameRunRemovesNothingMoreAndReturnsWhatTheRunRemoved()
    {
        var store = new FakeInventoryStore();
        await RunAsync(store, Azure(("rg-a", 2), ("rg-b", 2)), [GroupA, GroupB]);
        var time = new FakeTimeProvider(Now);
        var sync = new InventorySync(store, store, store, store, store, store, time);
        var runId = (await new InventoryRuns(store, store, time).StartAsync(Guid.NewGuid(), CancellationToken.None)).InventoryRunId;
        var first = await sync.RemoveUnconfiguredGroupsAsync([GroupA], runId, CancellationToken.None);

        var again = await sync.RemoveUnconfiguredGroupsAsync([GroupA], runId, CancellationToken.None);

        Assert.AreEqual("rg-b:2", Describe(first));
        Assert.AreEqual("rg-b:2", Describe(again), "A retry after a lost commit answer reports what the run removed, so the coordinator still logs it.");
        Assert.AreEqual(1, store.Scans.Count(s => s.Kind == InventoryScanKind.Removal), "No second removal record.");
        Assert.HasCount(2, store.Items);

        static string Describe(IReadOnlyList<UnconfiguredGroupRemoval> removals) => string.Join(';', removals.Select(r => $"{r.ResourceGroup}:{r.ItemsRemoved}"));
    }

    [TestMethod]
    public async Task AGroupWithOnlyAFailedScanStopsShowingItsLine()
    {
        var store = new FakeInventoryStore();
        var azure = Azure(("rg-a", 2)) with { Failing = new HashSet<string> { "rg-b" } };
        await RunAsync(store, azure, [GroupA, GroupB]);

        await RunAsync(store, azure, [GroupA]);

        Assert.IsEmpty(await FailedLinesAsync(store));
        Assert.AreEqual(0, store.Scans.Where(s => s.ResourceGroup == "rg-b").MaxBy(s => s.Id)!.ItemsRemoved);
    }

    [TestMethod]
    public async Task AnUnconfiguredGroupWhoseLastScanIsStillRunningIsSuperseded()
    {
        // A scan cut off by a shutdown stays Running for good.
        var store = new FakeInventoryStore();
        await new InventorySync(store, store, store, store, store, store, new FakeTimeProvider(Now)).StartAsync(GroupB, CancellationToken.None);

        await RunAsync(store, Azure(("rg-a", 2)), [GroupA]);

        var latestOfB = store.Scans.Where(s => s.ResourceGroup == "rg-b").MaxBy(s => s.Id)!;
        Assert.AreEqual(InventoryScanKind.Removal, latestOfB.Kind);
        Assert.AreEqual(InventoryScanStatus.Completed, latestOfB.Status);
    }

    [TestMethod]
    public async Task AsManyGroupsAsTheCapAreRefusedBecauseTheCountsMayBeIncomplete()
    {
        // rg-a holds most rows, so only the cap can refuse: 999 of 1999 rows is under half.
        var store = new FakeInventoryStore();
        for (var n = 1; n < InventoryItem.GroupsMaxCount; n++)
        {
            var group = $"rg-other-{n:D4}";
            store.Items.Add(InventoryItem.Create(
                $"/subscriptions/{Subscription}/resourceGroups/{group}/providers/Microsoft.Web/sites/site", Subscription, group,
                "site", "Microsoft.Web/sites", "westeurope", "{}", scanId: 1, Now));
        }

        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await RunAsync(store, Azure(("rg-a", InventoryItem.GroupsMaxCount)), [GroupA], logger);

        Assert.HasCount((2 * InventoryItem.GroupsMaxCount) - 1, store.Items, "Nothing is deleted.");
        Assert.AreEqual(InventoryScan.UnconfiguredRemovalRefusedCode, Value(Assert.ContainsSingle(logger.Entries), "ErrorCode"));
    }

    [TestMethod]
    public async Task EveryUnconfiguredGroupWithAFailedScanIsSupersededBeyondTheFirstPage()
    {
        var store = new FakeInventoryStore();
        var unconfigured = Enumerable.Range(0, (2 * InventoryScan.LatestPerGroupMaxCount) + 1).Select(n => $"rg-gone-{n:D4}").ToList();
        await SeedFailedScansAsync(store, unconfigured);

        await RunAsync(store, Azure(("rg-a", 2)), [GroupA]);

        Assert.IsTrue(
            unconfigured.All(g => store.Scans.Where(s => s.ResourceGroup == g).MaxBy(s => s.Id)!.Kind == InventoryScanKind.Removal),
            "Each of the three pages' groups gets its removal record.");
    }

    [TestMethod]
    public async Task AsManyFailedOrRunningGroupsAsTheGroupCapAreRefused()
    {
        var store = new FakeInventoryStore();
        await SeedFailedScansAsync(store, [.. Enumerable.Range(0, InventoryItem.GroupsMaxCount).Select(n => $"rg-gone-{n:D4}")]);
        var scans = store.Scans.Count;
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await RunAsync(store, Azure(("rg-a", 2)), [GroupA], logger);

        Assert.HasCount(scans + 1, store.Scans, "Only rg-a's scan; no removal record.");
        Assert.AreEqual(InventoryScan.UnconfiguredRemovalRefusedCode, Value(Assert.ContainsSingle(logger.Entries), "ErrorCode"));
    }

    [TestMethod]
    public async Task RemovingMostOfALargeInventoryIsRefused()
    {
        var store = new FakeInventoryStore();
        var azure = Azure(("rg-a", 1), ("rg-b", InventoryScan.MinRowsForShareCheck));
        await RunAsync(store, azure, [GroupA, GroupB]);
        var scans = store.Scans.Count;
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await RunAsync(store, azure, [GroupA], logger);

        Assert.AreEqual(InventoryScan.MinRowsForShareCheck, store.Items.Count(i => i.ResourceGroup == "rg-b"), "10 of 11 rows is over half: nothing is deleted.");
        Assert.HasCount(scans + 1, store.Scans, "Only rg-a's scan; no removal record.");
        Assert.AreEqual(InventoryScan.UnconfiguredRemovalRefusedCode, Value(Assert.ContainsSingle(logger.Entries), "ErrorCode"));
    }

    [TestMethod]
    public async Task RemovingAMinorityOfALargeInventoryIsAccepted()
    {
        var store = new FakeInventoryStore();
        var azure = Azure(("rg-a", 6), ("rg-b", 5));
        await RunAsync(store, azure, [GroupA, GroupB]);

        await RunAsync(store, azure, [GroupA]);

        Assert.HasCount(6, store.Items, "5 of 11 rows is under half.");
    }

    [TestMethod]
    public async Task AMistypedOnlyGroupKeepsItsRows()
    {
        // "rg-a" typed as "rg-aa": Resource Graph returns nothing for a group that doesn't exist, so the scan succeeds.
        var store = new FakeInventoryStore();
        var azure = Azure(("rg-a", 2));
        await RunAsync(store, azure, [GroupA]);
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await RunAsync(store, azure, [ResourceGroupScope.Create(Subscription, "rg-aa")], logger);

        Assert.HasCount(2, store.Items, "A configuration that would keep no rows is refused.");
        Assert.AreEqual(InventoryScan.UnconfiguredRemovalRefusedCode, Value(Assert.ContainsSingle(logger.Entries), "ErrorCode"));
    }

    [TestMethod]
    public async Task AnEmptyConfigurationDeletesNothingAndSaysSo()
    {
        var store = new FakeInventoryStore();
        var azure = Azure(("rg-a", 2));
        await RunAsync(store, azure, [GroupA]);
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await RunAsync(store, azure, [], logger);

        Assert.HasCount(2, store.Items);
        Assert.AreEqual(InventoryScan.UnconfiguredRemovalRefusedCode, Value(Assert.ContainsSingle(logger.Entries), "ErrorCode"));
    }

    [TestMethod]
    public async Task AGroupNameThatDiffersOnlyInCaseIsStillConfigured()
    {
        // Resource group names compare by ResourceGroupNames: case alone never makes another group.
        var store = new FakeInventoryStore();
        await RunAsync(store, Azure(("rg-a", 2)), [GroupA]);
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await RunAsync(store, Azure(("RG-A", 2)), [ResourceGroupScope.Create(Subscription, "RG-A")], logger);

        Assert.HasCount(2, store.Items);
        Assert.IsEmpty(logger.Entries, "Neither a removal nor a refusal.");
    }

    [TestMethod]
    public async Task TheSameGroupNameInAnotherSubscriptionIsNotConfigured()
    {
        var store = new FakeInventoryStore();
        var other = ResourceGroupScope.Create(Guid.Parse("22222222-2222-2222-2222-222222222222"), "rg-b");
        await RunAsync(store, Azure(("rg-a", 2), ("rg-b", 1)), [GroupA, other]);

        await RunAsync(store, Azure(("rg-a", 2), ("rg-b", 1)), [GroupA, GroupB]);

        Assert.IsFalse(store.Items.Any(i => i.SubscriptionId == other.SubscriptionId), "rg-b of the other subscription is gone.");
    }

    private static FakeGroupsInventoryReader Azure(params (string Group, int Count)[] groups) =>
        new(groups.ToDictionary(g => g.Group, g => g.Count, StringComparer.Ordinal));

    private static async Task RunAsync(FakeInventoryStore store, FakeGroupsInventoryReader reader, IReadOnlyList<ResourceGroupScope> scopes, RecordingLogger<InventorySyncCoordinator>? logger = null)
    {
        var sync = new InventorySync(store, store, store, store, store, store, new FakeTimeProvider(Now));
        var time = new FakeTimeProvider(Now);
        var runner = new FakeOperationRunner(sync, new InventoryScanner(reader), new InventoryRuns(store, store, time), new InventoryRetention(store, store, time), TestLeases.For(time));
        var coordinator = new InventorySyncCoordinator(runner, time, logger is null ? NullLogger<InventorySyncCoordinator>.Instance : logger);
        await coordinator.RunAsync(scopes, TimeSpan.FromDays(30), TestLeases.Timing, CancellationToken.None);
    }

    private static async Task SeedFailedScansAsync(FakeInventoryStore store, IReadOnlyList<string> groups)
    {
        foreach (var group in groups)
        {
            var scan = InventoryScan.Start(Subscription, group, Now);
            scan.Fail(0, InventoryScan.ScanErrorCode, Now);
            store.Add(scan);
        }

        await store.SaveAsync(CancellationToken.None);
    }

    private static async Task<IReadOnlyList<string>> FailedLinesAsync(FakeInventoryStore store)
    {
        var queries = InventoryReads.Queries(store, AppRoles.Admin);
        var perGroup = await queries.ListLatestFailedScanPerGroupAsync(CancellationToken.None);
        var failed = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, perGroup, isConfigured: true, timeZoneId: null);
        return failed;
    }

    private static string RowsOf(FakeInventoryStore store, string group) =>
        string.Join(',', store.Items.Where(i => i.ResourceGroup == group).OrderBy(i => i.Name, StringComparer.Ordinal).Select(i => i.Name));

    private static object? Value((LogLevel Level, IReadOnlyList<KeyValuePair<string, object?>> State, Exception? Exception) entry, string key) =>
        entry.State.SingleOrDefault(p => p.Key == key).Value;
}
