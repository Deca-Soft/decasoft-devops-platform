using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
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
        Assert.IsNull(result.RetryAtUtc, "The process that took the lease is running.");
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
        Assert.AreEqual(_time.GetUtcNow() + TestLeases.Timing.Duration, result.RetryAtUtc, "By then the lease is free even if its release failed too.");
    }

    [TestMethod]
    public async Task ARunThatFindsTheLeaseHeldWritesNothingAndSaysSoAtInformation()
    {
        var otherProcess = Guid.NewGuid();
        Assert.IsTrue((await TestLeases.For(_time, _leases).TryAcquireAsync(InventorySyncCoordinator.LeaseName, otherProcess, TestLeases.Timing.Duration, CancellationToken.None)).Acquired);
        var reader = new HookedReader(() => Assert.Fail("A run without the lease reads nothing from Azure."));

        var result = await RunAsync(reader, GroupA);

        Assert.AreEqual(InventoryRunEnd.LeaseHeldElsewhere, result.End);
        Assert.IsEmpty(_store.Runs);
        Assert.IsEmpty(_store.Scans);
        Assert.AreEqual(0, _store.ExpiredDeletes);
        var entry = Assert.ContainsSingle(_logger.Entries);
        Assert.AreEqual(LogLevel.Information, entry.Level);
        var heldUntil = _time.GetUtcNow() + TestLeases.Timing.Duration;
        Assert.AreEqual(heldUntil, entry.State.Single(p => p.Key == "HeldUntilUtc").Value, "An operator can tell a live run from a stale row.");
        Assert.AreEqual(heldUntil, result.RetryAtUtc);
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
    public async Task AHostStoppingMidRunStillReleasesItsLease()
    {
        using var stopping = new CancellationTokenSource();
        var reader = new HookedReader(() =>
        {
            stopping.Cancel();
            stopping.Token.ThrowIfCancellationRequested();
        });

        await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(reader, stopping.Token, GroupA));

        Assert.AreEqual(_time.GetUtcNow(), _leases.Row(InventorySyncCoordinator.LeaseName)?.ExpiresAtUtc, "The next process need not wait for the lease to expire.");
    }

    [TestMethod]
    public async Task ACommitWhoseAnswerWasLostStillGivesTheLeaseToItsOwner()
    {
        var leases = new FakeJobLeaseStore { ReportDuplicateAfterCommit = true };
        var owner = Guid.NewGuid();

        var acquired = await TestLeases.For(_time, leases).TryAcquireAsync(InventorySyncCoordinator.LeaseName, owner, TestLeases.Timing.Duration, CancellationToken.None);

        Assert.AreEqual(new JobLeaseAttempt(Acquired: true, HeldUntilUtc: null), acquired);
        Assert.AreEqual(owner, leases.Row(InventorySyncCoordinator.LeaseName)?.OwnerId);
    }

    [TestMethod]
    [DataRow(59, 10, DisplayName = "Duration under a minute")]
    [DataRow(86_401, 10, DisplayName = "Duration over a day")]
    [DataRow(300, 4, DisplayName = "Renewal under 5 seconds")]
    [DataRow(300, 151, DisplayName = "Renewal over half the duration")]
    public void ALeaseTimingOutsideItsLimitsIsRefused(int durationSeconds, int renewAfterSeconds) =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new JobLeaseTiming(TimeSpan.FromSeconds(durationSeconds), TimeSpan.FromSeconds(renewAfterSeconds)));

    [TestMethod]
    public async Task ALeaseLostAfterTheBatchesStopsTheRunBeforeTheScanCompletes()
    {
        var result = await RunLosingTheLeaseAfterAsync(typeof(InventoryScanner), typeof(int), nth: 1, GroupA);

        Assert.AreEqual(InventoryRunEnd.LeaseLost, result.End);
        Assert.AreEqual(InventoryScanStatus.Running, Assert.ContainsSingle(_store.Scans).Status);
        Assert.IsEmpty(_store.DeletedForScans, "The completion and its deletions didn't run.");
    }

    [TestMethod]
    public async Task ALeaseLostWhileAScanFailsStopsTheRunBeforeTheScanIsMarkedFailed()
    {
        var reader = new HookedReader(() =>
        {
            LoseTheLease();
            throw new InvalidOperationException("Resource Graph throttled the request.");
        });

        var result = await RunAsync(reader, GroupA);

        Assert.AreEqual(InventoryRunEnd.LeaseLost, result.End);
        Assert.AreEqual(InventoryScanStatus.Running, Assert.ContainsSingle(_store.Scans).Status);
    }

    [TestMethod]
    public async Task ALeaseLostAfterTheScansStopsTheRunBeforeTheRemoval()
    {
        await RunAsync(new HookedReader(() => { }), GroupA, GroupB);

        var result = await RunLosingTheLeaseAfterAsync(typeof(InventorySync), typeof(int), nth: 2, GroupA);

        Assert.AreEqual(InventoryRunEnd.LeaseLost, result.End);
        Assert.AreEqual(1, _store.Items.Count(i => i.ResourceGroup == GroupB.ResourceGroupName), "rg-b, no longer configured, keeps its row.");
        Assert.IsFalse(_store.Scans.Any(s => s.Kind == InventoryScanKind.Removal));
    }

    [TestMethod]
    public async Task ALeaseLostAfterTheRemovalStopsTheRunBeforeItIsFinished()
    {
        var result = await RunLosingTheLeaseAfterAsync(typeof(InventorySync), typeof(IReadOnlyList<UnconfiguredGroupRemoval>), nth: 1, GroupA);

        Assert.AreEqual(InventoryRunEnd.LeaseLost, result.End);
        Assert.IsNull(Assert.ContainsSingle(_store.Runs).FinishedAtUtc);
    }

    [TestMethod]
    public async Task ALeaseLostAfterTheRunFinishedStopsItBeforeRetention()
    {
        var result = await RunLosingTheLeaseAfterAsync(typeof(InventoryRuns), resultType: null, nth: 1, GroupA);

        Assert.AreEqual(InventoryRunEnd.LeaseLost, result.End);
        Assert.IsNotNull(Assert.ContainsSingle(_store.Runs).FinishedAtUtc);
        Assert.AreEqual(0, _store.ExpiredDeletes);
    }

    private void LoseTheLease()
    {
        _time.Advance(TestLeases.Timing.Duration + TimeSpan.FromSeconds(1));
        _leases.TakeOver(InventorySyncCoordinator.LeaseName);
    }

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

    private Task<InventoryRunResult> RunAsync(IInventoryReader reader, params ResourceGroupScope[] groups) =>
        RunAsync(reader, CancellationToken.None, groups);

    private Task<InventoryRunResult> RunAsync(IInventoryReader reader, CancellationToken cancellationToken, params ResourceGroupScope[] groups) =>
        Coordinator(Runner(reader)).RunAsync(groups, Keep, TestLeases.Timing, cancellationToken);

    // Another process takes the lease right after the nth step of that service and result type returns.
    private Task<InventoryRunResult> RunLosingTheLeaseAfterAsync(Type serviceType, Type? resultType, int nth, params ResourceGroupScope[] groups)
    {
        var runner = new StepHookRunner(Runner(new HookedReader(() => { })), serviceType, resultType, nth, LoseTheLease);
        return Coordinator(runner).RunAsync(groups, Keep, TestLeases.Timing, CancellationToken.None);
    }

    private FakeOperationRunner Runner(IInventoryReader reader) => new(
        new InventorySync(_store, _store, _store, _store, _store, _store, _time),
        new InventoryScanner(reader),
        new InventoryRuns(_store, _store, _time),
        new InventoryRetention(_store, _store, _time),
        TestLeases.For(_time, _leases));

    private InventorySyncCoordinator Coordinator(IBackgroundOperationRunner runner) => new(runner, _time, _logger);

    private sealed class StepHookRunner(IBackgroundOperationRunner inner, Type serviceType, Type? resultType, int nth, Action afterStep) : IBackgroundOperationRunner
    {
        private int _calls;

        public async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
            where TService : notnull
        {
            var result = await inner.RunAsync(operation, cancellationToken);
            AfterCall(typeof(TService), typeof(TResult));
            return result;
        }

        public async Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
            where TService : notnull
        {
            await inner.RunAsync(operation, cancellationToken);
            AfterCall(typeof(TService), null);
        }

        private void AfterCall(Type service, Type? result)
        {
            if (service == serviceType && result == resultType && ++_calls == nth)
            {
                afterStep();
            }
        }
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
