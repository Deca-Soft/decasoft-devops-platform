using System.Collections.Concurrent;
using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// The job's loop as the host registers it. Time moves only when a test advances the clock, and every wait is on a signal from the job.
[TestClass]
public sealed class InventorySyncJobLoopTests
{
    private const string Finished = "Inventory sync finished: 1 of 1 resource groups scanned.";
    private const string NothingToScan = "Inventory sync found nothing to scan: no project has an environment and Inventory:ResourceGroups lists no resource group.";
    private const string HeldAndRetrying = "Inventory sync did not run (LeaseHeldElsewhere); it tries once more at ";
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan LeaseExpiry = TimeSpan.FromMinutes(5);
    private const int TestTimeout = 60_000;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task EachIntervalRunsOneScan()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: true);
        await job.StartAsync(ct);
        await job.Log.WaitForLinesAsync(1, ct);

        job.Time.Advance(Interval);
        await job.Log.WaitForLinesAsync(2, ct);
        job.Time.Advance(Interval);
        await job.Log.WaitForLinesAsync(3, ct);
        await job.StopAsync(ct);

        Assert.AreEqual(3, job.Runner.Runs);
        CollectionAssert.AreEqual(new[] { Finished, Finished, Finished }, job.Log.Lines.ToArray());
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task ScanNowRunsAScanWithoutWaitingForTheInterval()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false);
        await job.StartAsync(ct);

        job.Trigger.RequestScan();
        await job.Log.WaitForLinesAsync(1, ct);
        await job.StopAsync(ct);

        Assert.AreEqual(1, job.Runner.Runs);
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task WithNothingToScanScanNowRecordsNothingAndAnEnvironmentAddedLaterIsScannedWithoutARestart()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false, configured: false);
        await job.StartAsync(ct);

        job.Trigger.RequestScan();
        await job.Log.WaitForLinesAsync(1, ct);
        var leaseOfTheEmptyRun = job.Leases.Row(InventorySyncCoordinator.LeaseName);
        var runsOfTheEmptyRun = job.Store.Runs.Count;
        job.Store.Environments.Add((1, new InventoryGroupKey(JobUnderTest.Subscription, "rg-a")));
        job.Trigger.RequestScan();
        await job.Log.WaitForLinesAsync(2, ct);
        await job.StopAsync(ct);

        Assert.AreEqual(NothingToScan, job.Log.Lines[0]);
        Assert.IsNull(leaseOfTheEmptyRun, "A run with nothing to scan doesn't take the job lease.");
        Assert.AreEqual(0, runsOfTheEmptyRun, "A run with nothing to scan records no run.");
        Assert.AreEqual(Finished, job.Log.Lines[1]);
        Assert.AreEqual("rg-a|Completed", string.Join(';', job.Store.Scans.Select(s => $"{s.ResourceGroup}|{s.Status}")));
        Assert.HasCount(2, job.Store.Items);
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task WhenEveryEnvironmentRowHasANameAzureNeverGivesAGroupTheJobNamesThemInsteadOfSayingThereAreNone()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false, configured: false);
        job.Store.Environments.Add((1, new InventoryGroupKey(JobUnderTest.Subscription, "rg with spaces")));
        await job.StartAsync(ct);

        job.Trigger.RequestScan();
        await job.Log.WaitForLinesAsync(1, ct);
        await job.StopAsync(ct);

        Assert.AreEqual(
            "Inventory sync found nothing it can scan: environments map only names Azure never gives a resource group (rg with spaces), and Inventory:ResourceGroups lists none.",
            Assert.ContainsSingle(job.Log.Lines));
        Assert.IsEmpty(job.Store.Runs);
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task RequestsWhileAScanRunsAddOneMoreScanNotOnePerRequest()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false);
        job.Runner.Hold(1);
        job.Runner.Hold(3);
        await job.StartAsync(ct);
        job.Trigger.RequestScan();
        await job.Runner.StartedAsync(1).WaitAsync(Patience, ct);

        job.Trigger.RequestScan();
        job.Trigger.RequestScan();
        job.Trigger.RequestScan();
        job.Runner.Release(1);
        await job.Log.WaitForLinesAsync(2, ct);
        job.Time.Advance(Interval);
        var third = await job.Runner.StartedAsync(3).WaitAsync(Patience, ct);
        await job.StopAsync(ct);

        Assert.AreEqual(JobUnderTest.Start + Interval, third, "The third scan is the tick's: a request left over from the first scan would have started it before the clock moved.");
        Assert.AreEqual(3, job.Runner.Runs);
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task StoppingTheHostDuringAScanCancelsItAndEndsTheLoopWithoutAnError()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: true);
        job.Runner.Hold(2);
        await job.StartAsync(ct);
        await job.Log.WaitForLinesAsync(1, ct);
        job.Trigger.RequestScan();
        await job.Runner.StartedAsync(2).WaitAsync(Patience, ct);

        await job.StopAsync(ct);

        Assert.IsTrue(job.Loop.IsCompletedSuccessfully, $"The loop ended as {job.Loop.Status}.");
        CollectionAssert.AreEqual(new[] { Finished }, job.Log.Lines.ToArray(), "The cancelled scan is neither reported as finished nor as crashed.");
        var cutOff = job.Store.Scans.MaxBy(s => s.Id)!;
        Assert.AreEqual(InventoryScanStatus.Running, cutOff.Status, "A scan cut off midway stays Running.");
        Assert.DoesNotContain(cutOff.Id, job.Store.DeletedForScans, "A scan cut off midway deletes nothing.");
        Assert.HasCount(2, job.Store.Items);
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task StoppingTheHostWhileTheJobWaitsEndsTheLoopWithoutAnError()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false);
        await job.StartAsync(ct);

        await job.StopAsync(ct);

        Assert.IsTrue(job.Loop.IsCompleted);
        Assert.IsFalse(job.Loop.IsFaulted, "BackgroundService treats a cancellation on stop as a clean end; a fault would be logged as a crash.");
        Assert.IsEmpty(job.Log.Lines);
        Assert.AreEqual(0, job.Runner.Runs);
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task ARunThatCrashesIsLoggedAndTheNextTickScansAgain()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: true);
        // The coordinator catches a failed scan; its log line throwing is a failure it doesn't catch.
        job.Runner.Fail(1, new InvalidOperationException("Resource Graph throttled the request."));
        job.Log.FailNextCoordinatorLine(new IOException("The log sink is unreachable."));
        await job.StartAsync(ct);
        await job.Log.WaitForLinesAsync(1, ct);

        job.Time.Advance(Interval);
        await job.Log.WaitForLinesAsync(2, ct);
        await job.StopAsync(ct);

        var lines = job.Log.Lines;
        Assert.HasCount(2, lines);
        Assert.StartsWith("Inventory sync stopped with ", lines[0]);
        Assert.AreEqual(Finished, lines[1]);
        Assert.AreEqual(2, job.Runner.Runs);
    }

    // The process before a deploy died mid-run and never released its lease.
    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task AScanOnStartThatFindsTheLeaseOfADeadProcessRunsWhenItExpiresNotAtTheNextTick()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: true);
        job.Leases.Hold(InventorySyncCoordinator.LeaseName, Guid.NewGuid(), JobUnderTest.Start + LeaseExpiry);
        await job.StartAsync(ct);
        await job.Log.WaitForLinesAsync(1, ct);

        job.Time.Advance(LeaseExpiry);
        var started = await job.Runner.StartedAsync(1).WaitAsync(Patience, ct);
        await job.Log.WaitForLinesAsync(2, ct);
        await job.StopAsync(ct);

        Assert.StartsWith(HeldAndRetrying, job.Log.Lines[0]);
        Assert.AreEqual(Finished, job.Log.Lines[1]);
        Assert.AreEqual(JobUnderTest.Start + LeaseExpiry, started);
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task AScanNowWhileAnotherProcessRunsRunsAfterIt()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false);
        var otherProcess = Guid.NewGuid();
        job.Leases.Hold(InventorySyncCoordinator.LeaseName, otherProcess, JobUnderTest.Start + LeaseExpiry);
        await job.StartAsync(ct);

        job.Trigger.RequestScan();
        await job.Log.WaitForLinesAsync(1, ct);
        job.Time.Advance(TimeSpan.FromMinutes(2));
        job.Leases.Hold(InventorySyncCoordinator.LeaseName, otherProcess, job.Time.GetUtcNow());
        job.Time.Advance(LeaseExpiry - TimeSpan.FromMinutes(2));
        var started = await job.Runner.StartedAsync(1).WaitAsync(Patience, ct);
        await job.Log.WaitForLinesAsync(2, ct);
        await job.StopAsync(ct);

        Assert.StartsWith(HeldAndRetrying, job.Log.Lines[0]);
        Assert.AreEqual(Finished, job.Log.Lines[1]);
        Assert.AreEqual(JobUnderTest.Start + LeaseExpiry, started, "The request ran once the other run's lease ended, not at the next tick.");
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task ARequestRetriesOnceAndThenLeavesTheScanToTheNextTick()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false);
        var otherProcess = Guid.NewGuid();
        job.Leases.Hold(InventorySyncCoordinator.LeaseName, otherProcess, JobUnderTest.Start + LeaseExpiry);
        await job.StartAsync(ct);
        job.Trigger.RequestScan();
        await job.Log.WaitForLinesAsync(1, ct);

        job.Leases.Hold(InventorySyncCoordinator.LeaseName, otherProcess, JobUnderTest.Start + (2 * LeaseExpiry));
        job.Time.Advance(LeaseExpiry);
        await job.Log.WaitForLinesAsync(2, ct);
        job.Time.Advance(Interval - LeaseExpiry);
        var started = await job.Runner.StartedAsync(1).WaitAsync(Patience, ct);
        await job.Log.WaitForLinesAsync(3, ct);
        await job.StopAsync(ct);

        Assert.StartsWith(HeldAndRetrying, job.Log.Lines[0]);
        Assert.StartsWith("Inventory sync did not run (LeaseHeldElsewhere) on its retry; the next tick runs it.", job.Log.Lines[1]);
        Assert.AreEqual(Finished, job.Log.Lines[2]);
        Assert.AreEqual(JobUnderTest.Start + Interval, started, "No third attempt between the retry and the tick.");
        Assert.AreEqual(1, job.Runner.Runs);
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task ARunThatScannedTellsTheOpenPagesOnce()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: true);
        var pages = job.ListenForRunEnds();
        await job.StartAsync(ct);

        await pages.WaitForAsync(1, ct);
        await job.StopAsync(ct);

        CollectionAssert.AreEqual(new[] { Finished }, pages.LastLineAtEachRunEnd.ToArray());
        CollectionAssert.AreEqual(new[] { InventoryRunEndKind.Ran }, pages.KindAtEachRunEnd.ToArray());
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task ARunWithNothingToScanTellsTheOpenPages()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false, configured: false);
        var pages = job.ListenForRunEnds();
        await job.StartAsync(ct);

        job.Trigger.RequestScan();
        await pages.WaitForAsync(1, ct);
        await job.StopAsync(ct);

        CollectionAssert.AreEqual(new[] { NothingToScan }, pages.LastLineAtEachRunEnd.ToArray());
        CollectionAssert.AreEqual(new[] { InventoryRunEndKind.Ran }, pages.KindAtEachRunEnd.ToArray());
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task ARunThatCrashesTellsTheOpenPages()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: true);
        job.Runner.Fail(1, new InvalidOperationException("Resource Graph throttled the request."));
        job.Log.FailNextCoordinatorLine(new IOException("The log sink is unreachable."));
        var pages = job.ListenForRunEnds();
        await job.StartAsync(ct);

        await pages.WaitForAsync(1, ct);
        await job.StopAsync(ct);

        var lastLine = Assert.ContainsSingle(pages.LastLineAtEachRunEnd);
        Assert.StartsWith("Inventory sync stopped with ", lastLine);
        Assert.AreEqual(InventoryRunEndKind.Ran, Assert.ContainsSingle(pages.KindAtEachRunEnd), "A crash ran; the page's own check says whether its scan finished.");
    }

    // A page told while the retry is still to come would stop waiting for the scan it asked for.
    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task ARequestThatRetriesTellsTheOpenPagesOnlyWhenItGivesUp()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false);
        var otherProcess = Guid.NewGuid();
        job.Leases.Hold(InventorySyncCoordinator.LeaseName, otherProcess, JobUnderTest.Start + LeaseExpiry);
        var pages = job.ListenForRunEnds();
        await job.StartAsync(ct);
        job.Trigger.RequestScan();
        await job.Log.WaitForLinesAsync(1, ct);

        job.Leases.Hold(InventorySyncCoordinator.LeaseName, otherProcess, JobUnderTest.Start + (2 * LeaseExpiry));
        job.Time.Advance(LeaseExpiry);
        await pages.WaitForAsync(1, ct);
        await job.StopAsync(ct);

        var lastLine = Assert.ContainsSingle(pages.LastLineAtEachRunEnd);
        Assert.StartsWith("Inventory sync did not run (LeaseHeldElsewhere) on its retry; the next tick runs it.", lastLine);
        Assert.AreEqual(InventoryRunEndKind.CouldNotRun, Assert.ContainsSingle(pages.KindAtEachRunEnd), "The page that asked must hear its scan was given up.");
    }

    // The tick takes the place of the request's retry: when it finds the lease held, the request is given up there.
    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task ATickThatReplacesARequestsRetryAndFindsTheLeaseHeldTellsThePagesTheScanCouldNotRun()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false);
        var otherProcess = Guid.NewGuid();
        job.Leases.Hold(InventorySyncCoordinator.LeaseName, otherProcess, JobUnderTest.Start + Interval + LeaseExpiry);
        var pages = job.ListenForRunEnds();
        await job.StartAsync(ct);
        job.Trigger.RequestScan();
        await job.Log.WaitForLinesAsync(1, ct);

        job.Time.Advance(Interval);
        await pages.WaitForAsync(1, ct);
        await job.StopAsync(ct);

        Assert.StartsWith(HeldAndRetrying, job.Log.Lines[0]);
        Assert.AreEqual(InventoryRunEndKind.CouldNotRun, Assert.ContainsSingle(pages.KindAtEachRunEnd));
        Assert.AreEqual(0, job.Runner.Runs);
    }

    // A request made while an attempt finds the lease held is still to run: telling the pages it couldn't would be false.
    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task ARequestMadeWhileATickFindsTheLeaseHeldIsReportedOnlyWhenItsOwnRetryGivesUp()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: true);
        var otherProcess = Guid.NewGuid();
        var pages = job.ListenForRunEnds();
        await job.StartAsync(ct);
        await pages.WaitForAsync(1, ct);
        job.Leases.Hold(InventorySyncCoordinator.LeaseName, otherProcess, JobUnderTest.Start + Interval + LeaseExpiry);
        job.Runner.BeforeNextGroupList(job.Trigger.RequestScan);

        job.Time.Advance(Interval);
        await job.Log.WaitForLinesAsync(2, ct);
        job.Leases.Hold(InventorySyncCoordinator.LeaseName, otherProcess, JobUnderTest.Start + (3 * Interval));
        job.Time.Advance(LeaseExpiry);
        await job.Log.WaitForLinesAsync(3, ct);
        await pages.WaitForAsync(2, ct);
        await job.StopAsync(ct);

        Assert.AreEqual(Finished, job.Log.Lines[0], "Arranged: the scan on start ran.");
        Assert.StartsWith(HeldAndRetrying, job.Log.Lines[1]);
        Assert.StartsWith("Inventory sync did not run (LeaseHeldElsewhere) on its retry; the next tick runs it.", job.Log.Lines[2]);
        CollectionAssert.AreEqual(new[] { InventoryRunEndKind.Ran, InventoryRunEndKind.CouldNotRun }, pages.KindAtEachRunEnd.ToArray());
        Assert.StartsWith("Inventory sync did not run (LeaseHeldElsewhere) on its retry", pages.LastLineAtEachRunEnd[1]);
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task APageHandlerThatThrowsNeitherFailsTheRunNorStopsTheJob()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: true);
        using var failing = job.RunEvents.Subscribe(_ => throw new ObjectDisposedException("circuit"));
        var pages = job.ListenForRunEnds();
        await job.StartAsync(ct);
        await pages.WaitForAsync(1, ct);

        job.Time.Advance(Interval);
        await pages.WaitForAsync(2, ct);
        await job.StopAsync(ct);

        Assert.IsFalse(job.Loop.IsFaulted, $"The loop ended as {job.Loop.Status}.");
        CollectionAssert.AreEqual(new[] { Finished, Finished }, pages.LastLineAtEachRunEnd.ToArray());
        Assert.AreEqual(2, job.Runner.Runs);
    }

    private sealed class JobUnderTest : IAsyncDisposable
    {
        public static readonly Guid Subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

        private readonly WebHostFactory _factory;
        private readonly List<IDisposable> _subscriptions = [];

        /// <param name="configured">Whether Inventory:ResourceGroups lists rg-a; without it, only the store's environments are scanned.</param>
        public JobUnderTest(bool scanOnStart, bool configured = true)
        {
            Runner = new ScriptedRunner(Time);
            var azure = new FakeGroupsInventoryReader(new Dictionary<string, int> { ["rg-a"] = 2 });
            var settings = new Dictionary<string, string>
            {
                ["Inventory:Interval"] = Interval.ToString("c", CultureInfo.InvariantCulture),
                ["Inventory:ScanOnStart"] = scanOnStart ? "true" : "false",
            };
            if (configured)
            {
                settings["Inventory:ResourceGroups:0:SubscriptionId"] = Subscription.ToString("D");
                settings["Inventory:ResourceGroups:0:ResourceGroup"] = "rg-a";
            }

            _factory = new WebHostFactory(
                timeProvider: Time,
                settings: settings,
                configureServices: services =>
                {
                    services.RemoveAll<IProjectEnvironmentRepository>();
                    services.AddSingleton<IProjectEnvironmentRepository>(Store);
                    services.RemoveAll<IInventoryItemRepository>();
                    services.RemoveAll<IInventoryScanRepository>();
                    services.RemoveAll<IInventoryRunRepository>();
                    services.RemoveAll<IUnitOfWork>();
                    services.RemoveAll<IInventoryReader>();
                    services.AddSingleton<IInventoryItemRepository>(Store);
                    services.AddSingleton<IInventoryScanRepository>(Store);
                    services.AddSingleton<IInventoryRunRepository>(Store);
                    services.RemoveAll<IInventoryRemovalRefusalRepository>();
                    services.RemoveAll<IAuditEntryRepository>();
                    services.AddSingleton<IInventoryRemovalRefusalRepository>(Store);
                    services.AddSingleton<IAuditEntryRepository>(Store);
                    services.AddSingleton<IUnitOfWork>(Store);
                    services.AddSingleton<IInventoryReader>(azure);
                    services.RemoveAll<JobLeases>();
                    services.AddSingleton(TestLeases.For(Time, Leases));
                    services.AddSingleton<ILoggerProvider>(Log);
                    var hostRunner = services.Single(d => d.ServiceType == typeof(IBackgroundOperationRunner));
                    services.Remove(hostRunner);
                    services.AddSingleton<IBackgroundOperationRunner>(sp =>
                        Runner.Around((IBackgroundOperationRunner)ActivatorUtilities.CreateInstance(sp, hostRunner.ImplementationType!)));
                });
        }

        public static DateTimeOffset Start { get; } = DateTimeOffset.Parse("2026-12-05T08:00:00Z", CultureInfo.InvariantCulture);

        public FakeTimeProvider Time { get; } = new(Start);

        public FakeInventoryStore Store { get; } = new();

        public FakeJobLeaseStore Leases { get; } = new();

        public JobLog Log { get; } = new();

        public ScriptedRunner Runner { get; }

        public IInventorySyncTrigger Trigger => _factory.Services.GetRequiredService<IInventorySyncTrigger>();

        public IInventoryRunEvents RunEvents => _factory.Services.GetRequiredService<IInventoryRunEvents>();

        /// <summary>Subscribes as an open page would, and keeps the job's last log line at each run end it hears.</summary>
        public RunEndListener ListenForRunEnds()
        {
            var listener = new RunEndListener(Log);
            _subscriptions.Add(RunEvents.Subscribe(listener.Heard));
            return listener;
        }

        public Task Loop => ((BackgroundService)Trigger).ExecuteTask ?? throw new InvalidOperationException("The job has not started.");

        public Task StartAsync(CancellationToken cancellationToken) => ((IHostedService)Trigger).StartAsync(cancellationToken);

        // Bounded, so a loop that ignores the stop fails the test instead of hanging the run.
        public async Task StopAsync(CancellationToken cancellationToken)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(Patience);
            await ((IHostedService)Trigger).StopAsync(patience.Token);
            Assert.IsTrue(Loop.IsCompleted, "The job's loop didn't end when the host stopped.");
        }

        public async ValueTask DisposeAsync()
        {
            using var patience = new CancellationTokenSource(Patience);
            await ((IHostedService)Trigger).StopAsync(patience.Token);
            foreach (var subscription in _subscriptions)
            {
                subscription.Dispose();
            }

            await _factory.DisposeAsync();
        }
    }

    // The host's runner with each run counted when it reaches Azure, where a test can hold it or make it fail.
    private sealed class ScriptedRunner(TimeProvider time) : IBackgroundOperationRunner
    {
        private readonly ConcurrentDictionary<int, TaskCompletionSource<DateTimeOffset>> _started = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource> _holds = new();
        private readonly ConcurrentDictionary<int, Exception> _failures = new();
        private IBackgroundOperationRunner? _inner;
        private Action? _beforeGroupList;
        private int _runs;

        public int Runs => Volatile.Read(ref _runs);

        public ScriptedRunner Around(IBackgroundOperationRunner inner)
        {
            _inner = inner;
            return this;
        }

        public Task<DateTimeOffset> StartedAsync(int run) => _started.GetOrAdd(run, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

        public void Hold(int run) => Signal(_holds, run);

        public void Release(int run) => Signal(_holds, run).TrySetResult();

        public void Fail(int run, Exception failure) => _failures[run] = failure;

        /// <summary>Runs <paramref name="action"/> inside the next attempt, as it lists the groups: before it tries for the lease.</summary>
        public void BeforeNextGroupList(Action action) => Volatile.Write(ref _beforeGroupList, action);

        public async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
            where TService : notnull
        {
            if (typeof(TService) == typeof(InventoryGroups) && Interlocked.Exchange(ref _beforeGroupList, null) is { } beforeGroupList)
            {
                beforeGroupList();
            }

            if (typeof(TService) == typeof(InventoryScanner))
            {
                var run = Interlocked.Increment(ref _runs);
                _started.GetOrAdd(run, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(time.GetUtcNow());
                if (_holds.TryGetValue(run, out var hold))
                {
                    await hold.Task.WaitAsync(cancellationToken);
                }

                if (_failures.TryGetValue(run, out var failure))
                {
                    throw failure;
                }
            }

            return await Inner.RunAsync(operation, cancellationToken);
        }

        public Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
            where TService : notnull => Inner.RunAsync(operation, cancellationToken);

        private IBackgroundOperationRunner Inner => _inner ?? throw new InvalidOperationException("The host has not built the runner yet.");

        private static TaskCompletionSource Signal(ConcurrentDictionary<int, TaskCompletionSource> signals, int run) =>
            signals.GetOrAdd(run, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    private sealed class RunEndListener(JobLog log)
    {
        private readonly Lock _lock = new();
        private readonly List<string?> _lastLines = [];
        private readonly List<InventoryRunEndKind> _kinds = [];
        private readonly List<(int Count, TaskCompletionSource Reached)> _waits = [];

        public IReadOnlyList<string?> LastLineAtEachRunEnd
        {
            get
            {
                lock (_lock)
                {
                    return [.. _lastLines];
                }
            }
        }

        public IReadOnlyList<InventoryRunEndKind> KindAtEachRunEnd
        {
            get
            {
                lock (_lock)
                {
                    return [.. _kinds];
                }
            }
        }

        public void Heard(InventoryRunEnded runEnd)
        {
            lock (_lock)
            {
                var lines = log.Lines;
                _lastLines.Add(lines.Count == 0 ? null : lines[^1]);
                _kinds.Add(runEnd.Kind);
                foreach (var wait in _waits.Where(w => w.Count <= _lastLines.Count))
                {
                    wait.Reached.TrySetResult();
                }
            }
        }

        public Task WaitForAsync(int count, CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                if (_lastLines.Count >= count)
                {
                    return Task.CompletedTask;
                }

                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waits.Add((count, reached));
                return reached.Task.WaitAsync(Patience, cancellationToken);
            }
        }
    }

    private sealed class JobLog : ILoggerProvider
    {
        private readonly Lock _lock = new();
        private readonly List<string> _lines = [];
        private readonly List<(int Count, TaskCompletionSource Reached)> _waits = [];
        private Exception? _coordinatorFailure;

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lock)
                {
                    return [.. _lines];
                }
            }
        }

        public void FailNextCoordinatorLine(Exception failure) => Volatile.Write(ref _coordinatorFailure, failure);

        public Task WaitForLinesAsync(int count, CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                if (_lines.Count >= count)
                {
                    return Task.CompletedTask;
                }

                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waits.Add((count, reached));
                return reached.Task.WaitAsync(Patience, cancellationToken);
            }
        }

        public ILogger CreateLogger(string categoryName) =>
            categoryName.EndsWith(".InventorySyncJob", StringComparison.Ordinal) ? new Writer(Add)
            : categoryName.EndsWith(".InventorySyncCoordinator", StringComparison.Ordinal) ? new Writer(_ => ThrowIfArmed())
            : NullLogger.Instance;

        public void Dispose()
        {
        }

        private void Add(string line)
        {
            lock (_lock)
            {
                _lines.Add(line);
                foreach (var wait in _waits.Where(w => w.Count <= _lines.Count))
                {
                    wait.Reached.TrySetResult();
                }
            }
        }

        private void ThrowIfArmed()
        {
            if (Interlocked.Exchange(ref _coordinatorFailure, null) is { } failure)
            {
                throw failure;
            }
        }

        private sealed class Writer(Action<string> write) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                ArgumentNullException.ThrowIfNull(formatter);
                write(formatter(state, exception));
            }
        }
    }
}
