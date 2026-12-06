using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

// Two processes on one database are pinned against real SQL in the integration tests; these pin what a run does with its lease.
[TestClass]
public sealed class InventoryJobLeaseTests
{
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly ResourceGroupScope GroupA = ResourceGroupScope.Create(Subscription, "rg-a");
    private static readonly ResourceGroupScope GroupB = ResourceGroupScope.Create(Subscription, "rg-b");
    private static readonly TimeSpan Keep = TimeSpan.FromDays(30);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero));
    private readonly FakeInventoryStore _store = new();
    private readonly FakeJobLeaseStore _leases = new();
    private readonly RecordingLogger<InventorySyncCoordinator> _logger = new();

    [TestMethod]
    public async Task ARunWhoseLeaseWasTakenOverStopsBeforeItsNextWrite()
    {
        var reader = new HookedReader(() =>
        {
            _time.Advance(TestLeases.Timing.Duration + TimeSpan.FromSeconds(1));
            _leases.TakeOver(InventorySyncCoordinator.LeaseName);
        });

        var result = await RunAsync(reader, GroupA, GroupB);

        Assert.AreEqual(InventoryRunEnd.LeaseLost, result.End);
        AssertStoppedAfterReadingGroupA();
        Assert.AreEqual("TakenOver", LoggedLeaseLossCause());
    }

    [TestMethod]
    public async Task ARunWhoseRenewalFailsStopsBeforeItsNextWrite()
    {
        var reader = new HookedReader(() =>
        {
            _time.Advance(TestLeases.Timing.RenewAfter);
            _leases.ExtendFailure = new TimeoutException("Server sql-secret did not answer.");
        });

        var result = await RunAsync(reader, GroupA, GroupB);

        Assert.AreEqual(InventoryRunEnd.LeaseLost, result.End);
        AssertStoppedAfterReadingGroupA();
        Assert.AreEqual(nameof(TimeoutException), LoggedLeaseLossCause(), "Invariant 11: the error's type, never its message.");
    }

    [TestMethod]
    public async Task ARunThatFindsTheLeaseHeldWritesNothingAndSaysSoAtInformation()
    {
        var otherProcess = Guid.NewGuid();
        Assert.IsTrue(await TestLeases.For(_time, _leases).TryAcquireAsync(InventorySyncCoordinator.LeaseName, otherProcess, TestLeases.Timing.Duration, CancellationToken.None));
        var reader = new HookedReader(() => Assert.Fail("A run without the lease reads nothing from Azure."));

        var result = await RunAsync(reader, GroupA);

        Assert.AreEqual(InventoryRunEnd.LeaseHeldElsewhere, result.End);
        Assert.IsEmpty(_store.Runs);
        Assert.IsEmpty(_store.Scans);
        Assert.AreEqual(0, _store.ExpiredDeletes);
        Assert.AreEqual(LogLevel.Information, Assert.ContainsSingle(_logger.Entries).Level);
        Assert.AreEqual(otherProcess, _leases.Row(InventorySyncCoordinator.LeaseName)?.OwnerId, "The holder's lease is untouched.");
    }

    [TestMethod]
    public async Task AFinishedRunReleasesItsLeaseSoTheNextRunNeedNotWaitForItToExpire()
    {
        var first = await RunAsync(new HookedReader(() => { }), GroupA);
        var second = await RunAsync(new HookedReader(() => { }), GroupA);

        Assert.AreEqual(InventoryRunEnd.Ran, first.End);
        Assert.AreEqual(InventoryRunEnd.Ran, second.End);
        Assert.AreEqual(_time.GetUtcNow(), _leases.Row(InventorySyncCoordinator.LeaseName)?.ExpiresAtUtc);
    }

    [TestMethod]
    public async Task ARunRenewsItsLeaseOnlyOnceARenewalIsDue()
    {
        var reads = 0;
        var reader = new HookedReader(() =>
        {
            if (++reads == 2)
            {
                _time.Advance(TestLeases.Timing.RenewAfter);
            }
        });

        var result = await RunAsync(reader, GroupA, GroupB);

        Assert.AreEqual(InventoryRunEnd.Ran, result.End);
        Assert.AreEqual(2, _leases.Extensions, "One renewal after the clock moved, then the release; none while it stood still.");
        Assert.AreEqual(_time.GetUtcNow(), _leases.Row(InventorySyncCoordinator.LeaseName)?.ExpiresAtUtc);
    }

    [TestMethod]
    public async Task ACommitWhoseAnswerWasLostStillGivesTheLeaseToItsOwner()
    {
        var leases = new FakeJobLeaseStore { ReportDuplicateAfterCommit = true };
        var owner = Guid.NewGuid();

        var acquired = await TestLeases.For(_time, leases).TryAcquireAsync(InventorySyncCoordinator.LeaseName, owner, TestLeases.Timing.Duration, CancellationToken.None);

        Assert.IsTrue(acquired);
        Assert.AreEqual(owner, leases.Row(InventorySyncCoordinator.LeaseName)?.OwnerId);
    }

    [TestMethod]
    [DataRow(59, 10, DisplayName = "Duration under a minute")]
    [DataRow(86_401, 10, DisplayName = "Duration over a day")]
    [DataRow(300, 4, DisplayName = "Renewal under 5 seconds")]
    [DataRow(300, 151, DisplayName = "Renewal over half the duration")]
    public void ALeaseTimingOutsideItsLimitsIsRefused(int durationSeconds, int renewAfterSeconds) =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new JobLeaseTiming(TimeSpan.FromSeconds(durationSeconds), TimeSpan.FromSeconds(renewAfterSeconds)));

    private void AssertStoppedAfterReadingGroupA()
    {
        Assert.IsEmpty(_store.Items, "The batch read before the loss is not written.");
        var scan = Assert.ContainsSingle(_store.Scans);
        Assert.AreEqual("rg-a|Running", $"{scan.ResourceGroup}|{scan.Status}", "rg-b never starts, and rg-a's scan is neither completed nor marked failed.");
        Assert.IsNull(Assert.ContainsSingle(_store.Runs).FinishedAtUtc);
        Assert.AreEqual(0, _store.ExpiredDeletes, "Retention doesn't run.");
    }

    private string? LoggedLeaseLossCause()
    {
        var entry = Assert.ContainsSingle(_logger.Entries.Where(e => e.State.Any(p => p.Key == "Cause")));
        Assert.AreEqual(LogLevel.Warning, entry.Level);
        Assert.IsNull(entry.Exception);
        return entry.State.Single(p => p.Key == "Cause").Value as string;
    }

    private Task<InventoryRunResult> RunAsync(IInventoryReader reader, params ResourceGroupScope[] groups)
    {
        var coordinator = new InventorySyncCoordinator(
            new FakeOperationRunner(
                new InventorySync(_store, _store, _store, _time),
                new InventoryScanner(reader),
                new InventoryRuns(_store, _store, _time),
                new InventoryRetention(_store, _store, _time),
                TestLeases.For(_time, _leases)),
            _time,
            _logger);
        return coordinator.RunAsync(groups, Keep, TestLeases.Timing, CancellationToken.None);
    }

    // One site per group; the hook runs inside each read, where a real run waits on Azure.
    private sealed class HookedReader(Action onRead) : IInventoryReader
    {
        public Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken)
        {
            onRead();
            InventoryResource site = new(
                $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}/providers/Microsoft.Web/sites/web",
                $"{scope.ResourceGroupName}-web",
                "Microsoft.Web/sites",
                "westeurope",
                new Dictionary<string, string>());
            return Task.FromResult(new InventoryPage([site], ContinuationToken: null, TotalRecords: 1));
        }
    }
}
