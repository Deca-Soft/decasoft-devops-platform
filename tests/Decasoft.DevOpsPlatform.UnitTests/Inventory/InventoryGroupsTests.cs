using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

// What a run scans (DOP-86): every environment's group and the configured ones, read at the start of each run.
[TestClass]
public sealed class InventoryGroupsTests
{
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherSubscription = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly TimeSpan Keep = TimeSpan.FromDays(30);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero));
    private readonly FakeInventoryStore _store = new();
    private readonly FakeJobLeaseStore _leases = new();

    [TestMethod]
    public async Task AnEnvironmentsGroupIsScannedWithNothingConfigured()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-env")));

        var result = await RunAsync(new Dictionary<string, int> { ["rg-env"] = 2 });

        Assert.AreEqual(InventoryRunEnd.Ran, result.End);
        Assert.AreEqual("rg-env", Assert.ContainsSingle(result.Outcomes).Scope.ResourceGroupName);
        Assert.AreEqual("rg-env-0;rg-env-1", string.Join(';', _store.Items.Select(i => i.Name).Order(StringComparer.Ordinal)));
    }

    [TestMethod]
    public async Task AGroupInTwoProjectsAndInTheConfigurationIsScannedOnce()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-shared")));
        _store.Environments.Add((2, new InventoryGroupKey(Subscription, "RG-SHARED")));

        var result = await RunAsync(new Dictionary<string, int> { ["Rg-Shared"] = 1 }, ResourceGroupScope.Create(Subscription, "Rg-Shared"));

        Assert.AreEqual("Rg-Shared", Assert.ContainsSingle(result.Outcomes).Scope.ResourceGroupName, "The configured spelling, read once.");
        Assert.ContainsSingle(_store.Scans);
    }

    [TestMethod]
    public async Task TheSameGroupNameInAnotherSubscriptionIsAnotherGroup()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-a")));
        _store.Environments.Add((2, new InventoryGroupKey(OtherSubscription, "rg-a")));

        var groups = await Groups().ListAsync(CancellationToken.None);

        Assert.AreEqual($"{Subscription}/rg-a;{OtherSubscription}/rg-a", string.Join(';', groups.Groups.Select(g => $"{g.SubscriptionId}/{g.ResourceGroupName}")));
    }

    [TestMethod]
    public async Task TheConfiguredGroupsComeFirstThenTheEnvironmentsInKeyOrder()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-c")));
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-a")));

        var groups = await Groups(ResourceGroupScope.Create(Subscription, "rg-z")).ListAsync(CancellationToken.None);

        Assert.AreEqual("rg-z;rg-a;rg-c", string.Join(';', groups.Groups.Select(g => g.ResourceGroupName)));
        Assert.IsFalse(groups.MoreThanListed);
    }

    [TestMethod]
    public async Task AnEnvironmentRowWhoseNameAzureNeverGivesAGroupIsLeftOutAndReportedNotLogged()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg with spaces")));
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-ok")));

        var groups = await Groups().ListAsync(CancellationToken.None);

        Assert.AreEqual("rg-ok", Assert.ContainsSingle(groups.Groups).ResourceGroupName);
        Assert.AreEqual("rg with spaces", Assert.ContainsSingle(groups.NotGroupNames));
    }

    [TestMethod]
    public async Task ARunLogsEachEnvironmentRowItCannotScan()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg with spaces")));
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-ok")));
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        var result = await RunAsync(new Dictionary<string, int>(), logger);

        Assert.AreEqual("rg-ok", Assert.ContainsSingle(result.Outcomes).Scope.ResourceGroupName);
        var entry = Assert.ContainsSingle(logger.Entries.Where(e => e.Level == LogLevel.Warning));
        Assert.AreEqual("rg with spaces", entry.State.Single(p => p.Key == "ResourceGroup").Value);
    }

    [TestMethod]
    public async Task WhetherAnythingIsInventoriedIsAskedAsAnExistenceCheckNotByBuildingTheList()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg with spaces")));

        var any = await Groups().AnyAsync(CancellationToken.None);
        var listed = await Groups().ListAsync(CancellationToken.None);

        Assert.IsTrue(any, "An environment row exists; whether its name can be scanned is the job's to report.");
        Assert.IsEmpty(listed.Groups);
    }

    [TestMethod]
    public async Task WithNothingToScanARunRecordsNothingAndTakesNoLease()
    {
        var result = await RunAsync(new Dictionary<string, int>());

        Assert.AreEqual(InventoryRunEnd.NothingToScan, result.End);
        Assert.IsEmpty(result.Outcomes);
        Assert.IsNull(result.RetryAtUtc, "Nothing to retry: a request or the next tick finds what was added since.");
        Assert.IsEmpty(_store.Runs);
        Assert.IsEmpty(_store.Scans);
        Assert.IsEmpty(_store.Refusals);
        Assert.IsNull(_leases.Row(InventorySyncCoordinator.LeaseName));
    }

    [TestMethod]
    public async Task AGroupWhoseLastEnvironmentWasRemovedIsRemovedByTheNextRun()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-keep")));
        _store.Environments.Add((2, new InventoryGroupKey(Subscription, "rg-gone")));
        var azure = new Dictionary<string, int> { ["rg-keep"] = 3, ["rg-gone"] = 2 };
        await RunAsync(azure);
        _store.Environments.RemoveAll(e => e.Group.ResourceGroup == "rg-gone");

        var result = await RunAsync(azure);

        Assert.AreEqual("rg-keep", Assert.ContainsSingle(result.Outcomes).Scope.ResourceGroupName);
        Assert.AreEqual("rg-keep-0;rg-keep-1;rg-keep-2", string.Join(';', _store.Items.Select(i => i.Name).Order(StringComparer.Ordinal)));
        var removal = _store.Scans.Where(s => s.ResourceGroup == "rg-gone").MaxBy(s => s.Id)!;
        Assert.AreEqual(InventoryScanKind.Removal, removal.Kind);
        Assert.AreEqual(2, removal.ItemsRemoved);
    }

    [TestMethod]
    public async Task RemovingTheLastEnvironmentOfAllLeavesEveryRowInPlace()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-only")));
        var azure = new Dictionary<string, int> { ["rg-only"] = 2 };
        await RunAsync(azure);
        _store.Environments.Clear();

        var result = await RunAsync(azure);

        Assert.AreEqual(InventoryRunEnd.NothingToScan, result.End);
        Assert.HasCount(2, _store.Items, "An empty list never reaches the removal step.");
        Assert.AreEqual(InventoryScanKind.Scan, _store.Scans.MaxBy(s => s.Id)!.Kind);
    }

    [TestMethod]
    public async Task TheRemovalStepStillRefusesAnEmptyList()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-only")));
        await RunAsync(new Dictionary<string, int> { ["rg-only"] = 2 });
        var sync = new InventorySync(_store, _store, _store, _store, _store, _store, _time);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => sync.RemoveUnconfiguredGroupsAsync([], CancellationToken.None));

        Assert.AreEqual(InventoryScan.UnconfiguredRemovalRefusedCode, error.Code);
        Assert.HasCount(2, _store.Items);
        Assert.AreEqual(InventoryRemovalRefusalReason.NoGroupConfigured, Assert.ContainsSingle(_store.Refusals).Reason);
    }

    [TestMethod]
    public async Task AListCutAtTheCapScansWhatItListsAndRemovesNothing()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-old")));
        await RunAsync(new Dictionary<string, int> { ["rg-old"] = 2 });
        _store.Environments.Clear();
        _store.Environments.AddRange(Enumerable.Range(0, InventoryItem.GroupsMaxCount + 1).Select(n => (1, new InventoryGroupKey(Subscription, $"rg-{n:D4}"))));
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        var result = await RunAsync(new Dictionary<string, int>(), logger);

        Assert.HasCount(InventoryItem.GroupsMaxCount, result.Outcomes);
        Assert.HasCount(2, _store.Items, "rg-old may be one of the groups past the cut, so it stays.");
        Assert.IsFalse(_store.Scans.Any(s => s.Kind == InventoryScanKind.Removal));
        Assert.IsEmpty(_store.Refusals, "The step never ran: run over the cut list, it would have refused a removal that keeps no rows.");
        Assert.ContainsSingle(logger.Entries.Where(e => e.Level == LogLevel.Warning && e.State.Any(p => p.Key == "Count")));
    }

    [TestMethod]
    public async Task AGroupMappedAgainWhileTheRunScansKeepsItsRows()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-keep")));
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-moved")));
        var azure = new Dictionary<string, int> { ["rg-keep"] = 3, ["rg-moved"] = 2 };
        await RunAsync(azure);
        _store.Environments.RemoveAll(e => e.Group.ResourceGroup == "rg-moved");
        var mappedAgain = new ReadHook(new FakeGroupsInventoryReader(azure), () => _store.Environments.Add((2, new InventoryGroupKey(Subscription, "rg-moved"))));

        var result = await RunAsync(mappedAgain, NullLogger<InventorySyncCoordinator>.Instance);

        Assert.AreEqual("rg-keep", Assert.ContainsSingle(result.Outcomes).Scope.ResourceGroupName, "The run started without rg-moved.");
        Assert.AreEqual(2, _store.Items.Count(i => i.ResourceGroup == "rg-moved"));
        Assert.IsFalse(_store.Scans.Any(s => s.Kind == InventoryScanKind.Removal));
    }

    [TestMethod]
    public async Task AGroupUnmappedWhileTheRunScansItKeepsItsRowsUntilTheNextRun()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-keep")));
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-leaving")));
        var azure = new Dictionary<string, int> { ["rg-keep"] = 3, ["rg-leaving"] = 2 };
        var unmapped = new ReadHook(new FakeGroupsInventoryReader(azure), () => _store.Environments.RemoveAll(e => e.Group.ResourceGroup == "rg-leaving"));

        await RunAsync(unmapped, NullLogger<InventorySyncCoordinator>.Instance);
        var keptUntilNow = _store.Items.Count(i => i.ResourceGroup == "rg-leaving");
        await RunAsync(azure);

        Assert.AreEqual(2, keptUntilNow, "The run that scanned it doesn't remove it.");
        Assert.AreEqual(0, _store.Items.Count(i => i.ResourceGroup == "rg-leaving"));
        Assert.AreEqual("rg-leaving", Assert.ContainsSingle(_store.Scans.Where(s => s.Kind == InventoryScanKind.Removal)).ResourceGroup);
    }

    [TestMethod]
    public async Task EveryEnvironmentRemovedWhileTheRunScansRemovesNothing()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-a")));
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-b")));
        var azure = new Dictionary<string, int> { ["rg-a"] = 1, ["rg-b"] = 1 };
        await RunAsync(azure);
        _store.Environments.RemoveAll(e => e.Group.ResourceGroup == "rg-b");
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await RunAsync(new ReadHook(new FakeGroupsInventoryReader(azure), _store.Environments.Clear), logger);

        Assert.HasCount(2, _store.Items, "rg-b, unmapped since before the run, waits for a run that sees a list.");
        Assert.IsEmpty(_store.Refusals, "The step never ran.");
        Assert.IsFalse(_store.Scans.Any(s => s.Kind == InventoryScanKind.Removal));
        Assert.ContainsSingle(logger.Entries.Where(e => e.Level == LogLevel.Warning));
    }

    [TestMethod]
    public async Task AListCutWhenReadAgainBeforeTheRemovalRemovesNothing()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-a")));
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-b")));
        var azure = new Dictionary<string, int> { ["rg-a"] = 1, ["rg-b"] = 1 };
        await RunAsync(azure);
        _store.Environments.RemoveAll(e => e.Group.ResourceGroup == "rg-b");
        var logger = new RecordingLogger<InventorySyncCoordinator>();
        var manyMapped = new ReadHook(
            new FakeGroupsInventoryReader(azure),
            () => _store.Environments.AddRange(Enumerable.Range(0, InventoryItem.GroupsMaxCount).Select(n => (3, new InventoryGroupKey(Subscription, $"rg-many-{n:D4}")))));

        await RunAsync(manyMapped, logger);

        Assert.AreEqual(1, _store.Items.Count(i => i.ResourceGroup == "rg-b"), "rg-b may be past the cut.");
        Assert.IsEmpty(_store.Refusals, "The step never ran.");
        Assert.IsFalse(_store.Scans.Any(s => s.Kind == InventoryScanKind.Removal));
        Assert.ContainsSingle(logger.Entries.Where(e => e.Level == LogLevel.Warning && e.State.Any(p => p.Key == "Count")));
    }

    [TestMethod]
    public async Task AListThatFailsWhenReadAgainBeforeTheRemovalRemovesNothingAndTheRunStillFinishes()
    {
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-a")));
        _store.Environments.Add((1, new InventoryGroupKey(Subscription, "rg-b")));
        var azure = new Dictionary<string, int> { ["rg-a"] = 1, ["rg-b"] = 1 };
        await RunAsync(azure);
        _store.Environments.RemoveAll(e => e.Group.ResourceGroup == "rg-b");
        var logger = new RecordingLogger<InventorySyncCoordinator>();
        var failing = new ReadHook(new FakeGroupsInventoryReader(azure), () => _store.ListGroupsFailure = new TimeoutException("The database did not answer."));

        var result = await RunAsync(failing, logger);

        Assert.AreEqual(InventoryRunEnd.Ran, result.End);
        Assert.HasCount(2, _store.Items);
        Assert.IsEmpty(_store.Refusals);
        Assert.IsFalse(_store.Scans.Any(s => s.Kind == InventoryScanKind.Removal));
        Assert.IsTrue(_store.Runs.All(r => r.FinishedAtUtc is not null), "The run is finished, so retention can move past it.");
        var entry = Assert.ContainsSingle(logger.Entries.Where(e => e.Level == LogLevel.Warning));
        Assert.AreEqual(nameof(TimeoutException), entry.State.Single(p => p.Key == "ErrorType").Value);
    }

    private InventoryGroups Groups(params ResourceGroupScope[] configured) => InventoryReads.Groups(_store, configured);

    private Task<InventoryRunResult> RunAsync(IReadOnlyDictionary<string, int> azure, params ResourceGroupScope[] configured) =>
        RunAsync(azure, NullLogger<InventorySyncCoordinator>.Instance, configured);

    private Task<InventoryRunResult> RunAsync(IReadOnlyDictionary<string, int> azure, ILogger<InventorySyncCoordinator> logger, params ResourceGroupScope[] configured) =>
        RunAsync(new FakeGroupsInventoryReader(azure), logger, configured);

    private Task<InventoryRunResult> RunAsync(IInventoryReader reader, ILogger<InventorySyncCoordinator> logger, params ResourceGroupScope[] configured)
    {
        var runner = new FakeOperationRunner(
            new InventorySync(_store, _store, _store, _store, _store, _store, _time),
            new InventoryScanner(reader),
            new InventoryRuns(_store, _store, _time),
            new InventoryRetention(_store, _store, _time),
            TestLeases.For(_time, _leases),
            Groups(configured));
        return new InventorySyncCoordinator(runner, _time, logger).RunAsync(Keep, TestLeases.Timing, CancellationToken.None);
    }

    // Runs once, on the run's first read of Azure: after the run read its list, before its removal step.
    private sealed class ReadHook(IInventoryReader inner, Action duringRead) : IInventoryReader
    {
        private Action? _duringRead = duringRead;

        public Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken)
        {
            Interlocked.Exchange(ref _duringRead, null)?.Invoke();
            return inner.ReadPageAsync(scope, continuationToken, cancellationToken);
        }
    }
}
