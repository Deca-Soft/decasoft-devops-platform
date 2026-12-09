using System.Collections.Concurrent;
using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// The preview job's loop as the host registers it, with its default lease timing. Time moves only when a test advances the clock.
[TestClass]
public sealed class PreviewJobLoopTests
{
    private const int TestTimeout = 60_000;
    private const string GivesUp = "open previews run at the next request, or read as not finished once they expire.";
    private static readonly TimeSpan RenewAfter = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public TestContext TestContext { get; set; } = null!;

    // A run queued before a restart, or by a process that stopped before its pass, has nobody else to wake the job.
    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task APassRunsWhenTheJobStartsWithoutAnyRequest()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new PreviewJobUnderTest();

        await job.StartAsync(ct);
        var attempted = await job.Runner.AttemptAsync(1).WaitAsync(Patience, ct);
        await job.Runner.ClaimAsync(1).WaitAsync(Patience, ct);
        await job.StopAsync(ct);

        Assert.AreEqual(PreviewJobUnderTest.Start, attempted);
    }

    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task APassThatCrashesIsTriedOnceMoreAfterTheRenewalIntervalAndACrashedRetryIsNotRepeated()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new PreviewJobUnderTest();
        job.Runner.Fail(1, new InvalidOperationException("The database is unreachable."));
        job.Runner.Fail(2, new InvalidOperationException("The database is unreachable."));
        job.Trigger.RequestRun();
        await job.StartAsync(ct);
        await job.Log.WaitForLinesAsync(1, ct);

        job.Time.Advance(RenewAfter);
        var retried = await job.Runner.AttemptAsync(2).WaitAsync(Patience, ct);
        await job.Log.WaitForLinesAsync(2, ct);
        await job.StopAsync(ct);

        Assert.StartsWith("Preview job stopped with InvalidOperationException; it tries once more at ", job.Log.Lines[0]);
        Assert.AreEqual(PreviewJobUnderTest.Start + RenewAfter, retried);
        Assert.AreEqual($"Preview job stopped with InvalidOperationException; {GivesUp}", job.Log.Lines[1]);
    }

    // The holder renews every RenewAfter, so its expiry keeps moving: waiting for it would wait for a dead holder only.
    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task APassThatFindsTheLeaseHeldTriesAgainAfterTheRenewalIntervalNotAtTheHoldersExpiry()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new PreviewJobUnderTest();
        var otherProcess = Guid.NewGuid();
        job.Leases.Hold(PreviewWorker.LeaseName, otherProcess, PreviewJobUnderTest.Start + TimeSpan.FromMinutes(5));
        job.Trigger.RequestRun();
        await job.StartAsync(ct);
        await job.Runner.AttemptAsync(1).WaitAsync(Patience, ct);
        await job.Log.WaitForLinesAsync(1, ct);

        job.Time.Advance(RenewAfter);
        var second = await job.Runner.AttemptAsync(2).WaitAsync(Patience, ct);
        await job.Log.WaitForLinesAsync(2, ct);
        job.Leases.Hold(PreviewWorker.LeaseName, otherProcess, job.Time.GetUtcNow());
        job.Time.Advance(RenewAfter);
        var third = await job.Runner.AttemptAsync(3).WaitAsync(Patience, ct);
        await job.Runner.ClaimAsync(1).WaitAsync(Patience, ct);
        await job.StopAsync(ct);

        Assert.AreEqual(PreviewJobUnderTest.Start + RenewAfter, second);
        Assert.AreEqual(PreviewJobUnderTest.Start + (2 * RenewAfter), third, "The holder released; the next retry took the lease.");
        Assert.StartsWith("Preview job did not finish its pass (LeaseHeldElsewhere); it tries again at ", job.Log.Lines[0]);
        Assert.StartsWith("Preview job did not finish its pass (LeaseHeldElsewhere); it tries again at ", job.Log.Lines[1], "A held lease is tried again each time.");
    }

    // A run the pass couldn't take or finish has nobody else to wake the job by its expiry, when a pass stores it as not finished.
    [TestMethod]
    [Timeout(TestTimeout, CooperativeCancellation = true)]
    public async Task APassThatLeavesAPreviewOpenRunsAgainWhenItExpires()
    {
        var ct = TestContext.CancellationToken;
        await using var job = new PreviewJobUnderTest();
        var expiry = PreviewJobUnderTest.Start + TimeSpan.FromMinutes(15);
        job.Runner.FirstOpenExpiry = expiry;
        job.Trigger.RequestRun();
        await job.StartAsync(ct);
        await job.Log.WaitForLinesAsync(1, ct);

        job.Time.Advance(expiry - PreviewJobUnderTest.Start);
        var atExpiry = await job.Runner.AttemptAsync(2).WaitAsync(Patience, ct);
        await job.StopAsync(ct);

        Assert.AreEqual(expiry, atExpiry);
        Assert.StartsWith("Preview job left previews it could not take or finish; it runs again when the first expires, at ", job.Log.Lines[0]);
    }

    private sealed class PreviewJobUnderTest : IAsyncDisposable
    {
        private readonly WebHostFactory _factory;

        public PreviewJobUnderTest()
        {
            Runner = new PassRunner(Time, TestLeases.For(Time, Leases));
            _factory = new WebHostFactory(
                timeProvider: Time,
                configureServices: services =>
                {
                    services.RemoveAll<IBackgroundOperationRunner>();
                    services.AddSingleton<IBackgroundOperationRunner>(Runner);
                    services.AddSingleton<ILoggerProvider>(Log);
                });
        }

        public static DateTimeOffset Start { get; } = DateTimeOffset.Parse("2026-12-07T08:00:00Z", CultureInfo.InvariantCulture);

        public FakeTimeProvider Time { get; } = new(Start);

        public FakeJobLeaseStore Leases { get; } = new();

        public PassRunner Runner { get; }

        public JobLog Log { get; } = new();

        public IPreviewQueueTrigger Trigger => _factory.Services.GetRequiredService<IPreviewQueueTrigger>();

        public Task StartAsync(CancellationToken cancellationToken) => ((IHostedService)Trigger).StartAsync(cancellationToken);

        // Bounded, so a loop that ignores the stop fails the test instead of hanging the run.
        public async Task StopAsync(CancellationToken cancellationToken)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(Patience);
            await ((IHostedService)Trigger).StopAsync(patience.Token);
            var loop = ((BackgroundService)Trigger).ExecuteTask;
            Assert.IsTrue(loop is null or { IsCompleted: true }, "The job's loop didn't end when the host stopped.");
        }

        public async ValueTask DisposeAsync()
        {
            using var patience = new CancellationTokenSource(Patience);
            await ((IHostedService)Trigger).StopAsync(patience.Token);
            await _factory.DisposeAsync();
        }
    }

    // Counts each pass's attempt at the lease, where a test can make it fail; a claim finds no run or verification queued, and only the first
    // pass finds a run left open when FirstOpenExpiry is set.
    private sealed class PassRunner(TimeProvider time, JobLeases leases) : IBackgroundOperationRunner
    {
        private readonly ConcurrentDictionary<int, TaskCompletionSource<DateTimeOffset>> _attempts = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource> _claims = new();
        private readonly ConcurrentDictionary<int, Exception> _failures = new();
        private readonly Lock _lock = new();
        private int _attemptCount;
        private int _claimCount;

        public DateTimeOffset? FirstOpenExpiry { get; set; }

        public Task<DateTimeOffset> AttemptAsync(int attempt) => _attempts.GetOrAdd(attempt, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

        public Task ClaimAsync(int claim) => _claims.GetOrAdd(claim, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

        public void Fail(int attempt, Exception failure) => _failures[attempt] = failure;

        public async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
            where TService : notnull
        {
            ArgumentNullException.ThrowIfNull(operation);
            // The pass then claims platform runs and verifications under the same lease: none is queued here.
            if (typeof(TService) == typeof(VerificationRuns) || typeof(TService) == typeof(Application.Requests.PlatformRunJobRuns))
            {
                return default!;
            }

            if (typeof(TService) == typeof(PreviewRuns) && typeof(TResult) == typeof(DateTimeOffset?))
            {
                lock (_lock)
                {
                    var openExpiry = FirstOpenExpiry;
                    FirstOpenExpiry = null;
                    return (TResult)(object?)openExpiry!;
                }
            }

            if (typeof(TService) == typeof(PreviewRuns))
            {
                var claim = Interlocked.Increment(ref _claimCount);
                _claims.GetOrAdd(claim, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
                return default!;
            }

            if (typeof(TService) != typeof(JobLeases))
            {
                throw new NotSupportedException($"The preview job's pass doesn't run {typeof(TService).Name} here.");
            }

            if (typeof(TResult) == typeof(JobLeaseAttempt))
            {
                var attempt = Interlocked.Increment(ref _attemptCount);
                _attempts.GetOrAdd(attempt, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(time.GetUtcNow());
                if (_failures.TryGetValue(attempt, out var failure))
                {
                    throw failure;
                }
            }

            return await operation((TService)(object)leases, cancellationToken);
        }

        public Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
            where TService : notnull
        {
            ArgumentNullException.ThrowIfNull(operation);
            return typeof(TService) == typeof(JobLeases)
                ? operation((TService)(object)leases, cancellationToken)
                : throw new NotSupportedException($"The preview job's pass doesn't run {typeof(TService).Name} here.");
        }
    }

    private sealed class JobLog : ILoggerProvider
    {
        private readonly Lock _lock = new();
        private readonly List<string> _lines = [];
        private readonly List<(int Count, TaskCompletionSource Reached)> _waits = [];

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
            categoryName.EndsWith(".PreviewJob", StringComparison.Ordinal) ? new Writer(Add) : NullLogger.Instance;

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
