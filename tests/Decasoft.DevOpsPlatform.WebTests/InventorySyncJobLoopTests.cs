using System.Collections.Concurrent;
using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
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
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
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
    public async Task ScanNowRunsAScanWithoutWaitingForTheInterval()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false);
        await job.StartAsync(ct);

        job.Trigger.RequestScan();
        await job.Log.WaitForLinesAsync(1, ct);
        await job.StopAsync(ct);

        Assert.AreEqual(1, job.Runner.Runs);
        Assert.AreEqual(JobUnderTest.Start, job.Time.GetUtcNow(), "The clock never moved, so no tick ran the scan.");
    }

    [TestMethod]
    public async Task RequestsWhileAScanRunsAddOneMoreScanNotOnePerRequest()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: false);
        job.Runner.Hold(1);
        await job.StartAsync(ct);
        job.Trigger.RequestScan();
        await job.Runner.StartedAsync(1).WaitAsync(Patience, ct);

        job.Trigger.RequestScan();
        job.Trigger.RequestScan();
        job.Trigger.RequestScan();
        job.Runner.Release(1);
        await job.Log.WaitForLinesAsync(2, ct);
        job.Trigger.RequestScan();
        await job.Log.WaitForLinesAsync(3, ct);
        await job.StopAsync(ct);

        Assert.AreEqual(3, job.Runner.Runs, "Three requests during the first scan make one scan; the request after it makes another.");
    }

    [TestMethod]
    public async Task StoppingTheHostDuringAScanCancelsItAndEndsTheLoopWithoutAnError()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new JobUnderTest(scanOnStart: true);
        job.Runner.Hold(1);
        await job.StartAsync(ct);
        await job.Runner.StartedAsync(1).WaitAsync(Patience, ct);

        await job.StopAsync(ct);

        Assert.IsTrue(job.Loop.IsCompletedSuccessfully, $"The loop ended as {job.Loop.Status}.");
        Assert.IsEmpty(job.Log.Lines, "A cancelled scan is neither reported as finished nor as crashed.");
        Assert.AreEqual(InventoryScanStatus.Running, job.Store.Scans.Single().Status, "A scan cut off midway stays Running and deletes nothing.");
    }

    [TestMethod]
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

        CollectionAssert.AreEqual(
            new[] { "Inventory sync stopped with AggregateException; it runs again on the next tick.", Finished },
            job.Log.Lines.ToArray());
        Assert.AreEqual(2, job.Runner.Runs);
    }

    private sealed class JobUnderTest : IAsyncDisposable
    {
        private const string Subscription = "00000000-0000-0000-0000-0000000000a1";

        private readonly WebHostFactory _factory;

        public JobUnderTest(bool scanOnStart)
        {
            var azure = new FakeGroupsInventoryReader(new Dictionary<string, int> { ["rg-a"] = 2 });
            _factory = new WebHostFactory(
                timeProvider: Time,
                settings: new Dictionary<string, string>
                {
                    ["Inventory:ResourceGroups:0:SubscriptionId"] = Subscription,
                    ["Inventory:ResourceGroups:0:ResourceGroup"] = "rg-a",
                    ["Inventory:Interval"] = Interval.ToString("c", CultureInfo.InvariantCulture),
                    ["Inventory:ScanOnStart"] = scanOnStart ? "true" : "false",
                },
                configureServices: services =>
                {
                    services.RemoveAll<IInventoryItemRepository>();
                    services.RemoveAll<IInventoryScanRepository>();
                    services.RemoveAll<IUnitOfWork>();
                    services.RemoveAll<IInventoryReader>();
                    services.AddSingleton<IInventoryItemRepository>(Store);
                    services.AddSingleton<IInventoryScanRepository>(Store);
                    services.AddSingleton<IUnitOfWork>(Store);
                    services.AddSingleton<IInventoryReader>(azure);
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

        public JobLog Log { get; } = new();

        public ScriptedRunner Runner { get; } = new();

        public IInventorySyncTrigger Trigger => _factory.Services.GetRequiredService<IInventorySyncTrigger>();

        public Task Loop => ((BackgroundService)Trigger).ExecuteTask ?? throw new InvalidOperationException("The job has not started.");

        public Task StartAsync(CancellationToken cancellationToken) => ((IHostedService)Trigger).StartAsync(cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken) => ((IHostedService)Trigger).StopAsync(cancellationToken);

        public async ValueTask DisposeAsync()
        {
            await StopAsync(CancellationToken.None);
            await _factory.DisposeAsync();
        }
    }

    // The host's runner with each run counted when it reaches Azure, where a test can hold it or make it fail.
    private sealed class ScriptedRunner : IBackgroundOperationRunner
    {
        private readonly ConcurrentDictionary<int, TaskCompletionSource> _started = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource> _holds = new();
        private readonly ConcurrentDictionary<int, Exception> _failures = new();
        private IBackgroundOperationRunner? _inner;
        private int _runs;

        public int Runs => Volatile.Read(ref _runs);

        public ScriptedRunner Around(IBackgroundOperationRunner inner)
        {
            _inner = inner;
            return this;
        }

        public Task StartedAsync(int run) => Signal(_started, run).Task;

        public void Hold(int run) => Signal(_holds, run);

        public void Release(int run) => Signal(_holds, run).TrySetResult();

        public void Fail(int run, Exception failure) => _failures[run] = failure;

        public async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
            where TService : notnull
        {
            if (typeof(TService) == typeof(InventoryScanner))
            {
                var run = Interlocked.Increment(ref _runs);
                Signal(_started, run).TrySetResult();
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
