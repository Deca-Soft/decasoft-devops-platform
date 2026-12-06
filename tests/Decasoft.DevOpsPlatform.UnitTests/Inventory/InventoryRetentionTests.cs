using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

// What each pass deletes is pinned against real SQL in the integration tests; these pin the pass itself.
[TestClass]
public sealed class InventoryRetentionTests
{
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly TimeSpan Keep = TimeSpan.FromDays(30);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero));

    [TestMethod]
    public async Task APassDeletesAtMostItsBatchesAndTheNextPassDeletesTheRest()
    {
        const int Expired = (InventoryRetention.MaxBatchesPerPass * InventoryRetention.BatchSize) + 501;
        var store = new FakeInventoryStore();
        await SeedAsync(store, Enumerable.Range(0, Expired + 1).Select(_ => Completed("rg-a", _time.GetUtcNow() - Keep - TimeSpan.FromDays(1))));
        var retention = new InventoryRetention(store, store, _time);

        var first = await retention.DeleteExpiredAsync(Keep, CancellationToken.None);
        var callsInFirstPass = store.ExpiredDeletes;
        var second = await retention.DeleteExpiredAsync(Keep, CancellationToken.None);

        Assert.AreEqual(InventoryRetention.MaxBatchesPerPass * InventoryRetention.BatchSize, first.ScansDeleted);
        Assert.AreEqual(InventoryRetention.MaxBatchesPerPass, callsInFirstPass, "One pass is bounded, however large the backlog.");
        Assert.AreEqual(501, second.ScansDeleted);
        Assert.AreEqual(store.Scans.Max(s => s.Id), Assert.ContainsSingle(store.Scans).Id, "The group's newest record stays.");
    }

    [TestMethod]
    public async Task RepeatingAPassDeletesNothingMore()
    {
        var store = new FakeInventoryStore();
        var old = _time.GetUtcNow() - Keep - TimeSpan.FromDays(10);
        await SeedAsync(store, [Completed("rg-a", old), Completed("rg-a", old), Completed("rg-a", old)]);
        var retention = new InventoryRetention(store, store, _time);

        var first = await retention.DeleteExpiredAsync(Keep, CancellationToken.None);
        var second = await retention.DeleteExpiredAsync(Keep, CancellationToken.None);

        Assert.AreEqual(new InventoryRetentionResult(2, 0), first);
        Assert.AreEqual(new InventoryRetentionResult(0, 0), second);
        Assert.HasCount(1, store.Scans);
    }

    [TestMethod]
    public async Task AnOldRunIsDeletedInTheSamePassAsItsLastRecords()
    {
        var store = new FakeInventoryStore();
        var old = _time.GetUtcNow() - Keep - TimeSpan.FromDays(10);
        var oldRun = await SeedRunAsync(store, old);
        await SeedAsync(store, [Completed("rg-a", old, oldRun)]);
        var latestRun = await SeedRunAsync(store, old.AddHours(6));
        await SeedAsync(store, [Completed("rg-a", old.AddHours(6), latestRun)]);

        var result = await new InventoryRetention(store, store, _time).DeleteExpiredAsync(Keep, CancellationToken.None);

        Assert.AreEqual(new InventoryRetentionResult(1, 1), result);
        Assert.AreEqual(latestRun, Assert.ContainsSingle(store.Runs).Id, "The latest finished run stays however old it is.");
        Assert.AreEqual(latestRun, Assert.ContainsSingle(store.Scans).InventoryRunId);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    [DataRow(23)]
    public async Task ARetentionUnderADayIsRefusedAndDeletesNothing(int hours)
    {
        var store = new FakeInventoryStore();
        var old = _time.GetUtcNow() - TimeSpan.FromDays(400);
        await SeedAsync(store, [Completed("rg-a", old), Completed("rg-a", old)]);

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => new InventoryRetention(store, store, _time).DeleteExpiredAsync(TimeSpan.FromHours(hours), CancellationToken.None));

        Assert.HasCount(2, store.Scans);
        Assert.AreEqual(0, store.ExpiredDeletes);
    }

    [TestMethod]
    public async Task AFailedPassIsLoggedWithItsTypeOnlyAndTheJobGoesOn()
    {
        var store = new FakeInventoryStore { ExpiredDeleteFailure = new TimeoutException("Server rg-secret did not answer.") };
        var logger = new RecordingLogger<InventorySyncCoordinator>();
        var coordinator = new InventorySyncCoordinator(new FakeOperationRunner(new InventoryRetention(store, store, _time)), _time, logger);

        await coordinator.DeleteExpiredAsync(Keep, CancellationToken.None);

        var entry = Assert.ContainsSingle(logger.Entries);
        Assert.AreEqual(LogLevel.Warning, entry.Level);
        Assert.IsTrue(entry.State.Any(p => p.Key == "ErrorType" && Equals(p.Value, nameof(TimeoutException))));
        Assert.IsNull(entry.Exception, "Invariant 11: the exception, and its message, stay out of the log.");
    }

    [TestMethod]
    public async Task APassThatDeletedRecordsLogsItsCountsOnce()
    {
        var store = new FakeInventoryStore();
        var old = _time.GetUtcNow() - Keep - TimeSpan.FromDays(10);
        await SeedAsync(store, [Completed("rg-a", old), Completed("rg-a", old)]);
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await new InventorySyncCoordinator(new FakeOperationRunner(new InventoryRetention(store, store, _time)), _time, logger).DeleteExpiredAsync(Keep, CancellationToken.None);

        var entry = Assert.ContainsSingle(logger.Entries);
        Assert.AreEqual(LogLevel.Information, entry.Level);
        Assert.IsTrue(entry.State.Any(p => p.Key == "ScansDeleted" && Equals(p.Value, 1)));
    }

    [TestMethod]
    public async Task APassThatDeletedNothingLogsNothing()
    {
        var store = new FakeInventoryStore();
        await SeedAsync(store, [Completed("rg-a", _time.GetUtcNow()), Completed("rg-a", _time.GetUtcNow())]);
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await new InventorySyncCoordinator(new FakeOperationRunner(new InventoryRetention(store, store, _time)), _time, logger).DeleteExpiredAsync(Keep, CancellationToken.None);

        Assert.IsEmpty(logger.Entries);
        Assert.HasCount(2, store.Scans, "Both records are inside the retention.");
    }

    [TestMethod]
    public async Task TheHostStoppingDuringAPassEndsItWithoutALogLine()
    {
        var store = new FakeInventoryStore { ExpiredDeleteFailure = new OperationCanceledException() };
        var logger = new RecordingLogger<InventorySyncCoordinator>();
        using var stopping = new CancellationTokenSource();
        await stopping.CancelAsync();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => new InventorySyncCoordinator(new FakeOperationRunner(new InventoryRetention(store, store, _time)), _time, logger).DeleteExpiredAsync(Keep, stopping.Token));

        Assert.IsEmpty(logger.Entries);
    }

    [TestMethod]
    public async Task ARunDeletesExpiredRecordsOnceItHasFinished()
    {
        var store = new FakeInventoryStore();
        var old = _time.GetUtcNow() - Keep - TimeSpan.FromDays(10);
        await SeedAsync(store, [Completed("rg-a", old), Completed("rg-a", old)]);
        var group = ResourceGroupScope.Create(Subscription, "rg-a");

        await Coordinator(store).RunAsync([group], Keep, TestLeases.Timing, CancellationToken.None);

        var run = Assert.ContainsSingle(store.Runs);
        Assert.IsNotNull(run.FinishedAtUtc);
        Assert.AreEqual(run.Id, Assert.ContainsSingle(store.Scans).InventoryRunId, "Both old records went; the run's own scan stays.");
    }

    [TestMethod]
    public async Task ARunWithARetentionUnderADayIsRefusedBeforeItStarts()
    {
        var store = new FakeInventoryStore();

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => Coordinator(store).RunAsync([ResourceGroupScope.Create(Subscription, "rg-a")], TimeSpan.FromHours(23), TestLeases.Timing, CancellationToken.None));

        Assert.IsEmpty(store.Runs);
        Assert.IsEmpty(store.Scans);
    }

    private InventorySyncCoordinator Coordinator(FakeInventoryStore store) => new(
        new FakeOperationRunner(
            new InventorySync(store, store, store, store, store, store, _time),
            new InventoryScanner(new FakeGroupsInventoryReader(new Dictionary<string, int> { ["rg-a"] = 1 })),
            new InventoryRuns(store, store, _time),
            new InventoryRetention(store, store, _time),
            TestLeases.For(_time)),
        _time,
        new RecordingLogger<InventorySyncCoordinator>());

    private static InventoryScan Completed(string group, DateTimeOffset at, int? inventoryRunId = null)
    {
        var scan = inventoryRunId is { } runId ? InventoryScan.Start(Subscription, group, at, runId) : InventoryScan.Start(Subscription, group, at);
        scan.Complete(1, 0, at);
        return scan;
    }

    private static async Task SeedAsync(FakeInventoryStore store, IEnumerable<InventoryScan> scans)
    {
        foreach (var scan in scans)
        {
            store.Add(scan);
        }

        await store.SaveAsync(CancellationToken.None);
    }

    private static async Task<int> SeedRunAsync(FakeInventoryStore store, DateTimeOffset startedAt)
    {
        var run = InventoryRun.Start(Guid.NewGuid(), startedAt);
        run.Finish(run.Version, startedAt.AddMinutes(5));
        store.Add(run);
        await store.SaveAsync(CancellationToken.None);
        return run.Id;
    }
}
