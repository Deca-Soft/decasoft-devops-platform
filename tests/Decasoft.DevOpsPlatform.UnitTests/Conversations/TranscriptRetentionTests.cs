using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Jobs;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

[TestClass]
public sealed class TranscriptRetentionTests
{
    private const int Retention = 365;

    private static readonly DateTimeOffset Now = new(2027, 12, 8, 3, 0, 0, TimeSpan.Zero);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ARunTriesAtMostItsAttemptCapOnePerCallInIdOrderAndSaysItStoppedThere()
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded(TranscriptRetentionWorker.MaxAttemptsPerPass + 50, idleDays: Retention + 1);
        var calls = 0;
        store.AfterDelete = _ => calls++;
        var logger = new RecordingLogger<TranscriptRetentionWorker>();

        var result = await Worker(time, store, new FakeJobLeaseStore(), logger).RunAsync(Retention, TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual($"{LeasedPassEnd.Ran}|{TranscriptRetentionWorker.MaxAttemptsPerPass}", $"{result.End}|{result.Deleted}");
        Assert.AreEqual(TranscriptRetentionWorker.MaxAttemptsPerPass, calls, "One procedure call, and so one transaction, per conversation.");
        CollectionAssert.AreEqual(Enumerable.Range(1, TranscriptRetentionWorker.MaxAttemptsPerPass).ToArray(), store.Deleted.ToArray());
        Assert.AreEqual(TranscriptRetentionWorker.MaxAttemptsPerPass, Value(logger.Entries.Single(e => e.Level == LogLevel.Warning), "MaxAttempts"));
    }

    [TestMethod]
    public async Task ARunWithFewerCandidatesThanItsCapEndsWithoutSayingItStoppedAtTheCap()
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded((TranscriptRetentionWorker.PageSize * 2) + 1, idleDays: Retention + 1);
        var logger = new RecordingLogger<TranscriptRetentionWorker>();

        var result = await Worker(time, store, new FakeJobLeaseStore(), logger).RunAsync(Retention, TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual((TranscriptRetentionWorker.PageSize * 2) + 1, result.Deleted);
        Assert.IsFalse(logger.Entries.Any(e => e.Level == LogLevel.Warning));
    }

    [TestMethod]
    public async Task AConversationNoLongerEligibleWhenItsTurnComesIsLeftAndTheRunGoesOn()
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded(3, idleDays: Retention + 1);
        store.NoLongerEligible.Add(2);

        var result = await Worker(time, store, new FakeJobLeaseStore()).RunAsync(Retention, TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual(2, result.Deleted);
        Assert.AreEqual("1,3", string.Join(',', store.Deleted));
    }

    [TestMethod]
    public async Task AFailedDeleteIsLoggedWithItsConversationAndCodeAndTheRunGoesOn()
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded(4, idleDays: Retention + 1);
        store.DeleteFailures[2] = () => new InvalidOperationException("The DELETE statement conflicted with the REFERENCE constraint.");
        store.DeleteFailures[3] = () => new DomainException("persistence.something_refused", DomainErrorKind.Conflict, "Refused.");
        var logger = new RecordingLogger<TranscriptRetentionWorker>();

        var result = await Worker(time, store, new FakeJobLeaseStore(), logger).RunAsync(Retention, TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual($"{LeasedPassEnd.Ran}|2", $"{result.End}|{result.Deleted}");
        Assert.AreEqual("1,4", string.Join(',', store.Deleted));
        var failures = logger.Entries.Where(e => e.Level == LogLevel.Error).ToArray();
        Assert.AreEqual(
            $"2|{ConversationErrorCodes.RetentionDeleteFailed}|{nameof(InvalidOperationException)};3|persistence.something_refused|{nameof(DomainException)}",
            string.Join(';', failures.Select(e => $"{Value(e, "ConversationId")}|{Value(e, "Code")}|{Value(e, "ErrorType")}")));
        Assert.IsFalse(failures.Any(e => e.State.Any(p => p.Value is string text && text.Contains("REFERENCE", StringComparison.Ordinal))), "Never the exception's text.");
    }

    [TestMethod]
    public async Task AConversationBehindMoreUndeletableOnesThanTheOldCapIsStillDeletedInTheSamePass()
    {
        const int Undeletable = 250;
        var time = new FakeTimeProvider(Now);
        var store = Seeded(Undeletable + 1, idleDays: Retention + 1);
        for (var conversationId = 1; conversationId <= Undeletable; conversationId++)
        {
            store.DeleteFailures[conversationId] = () => new InvalidOperationException("Refused.");
        }

        var result = await Worker(time, store, new FakeJobLeaseStore()).RunAsync(Retention, TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual($"{LeasedPassEnd.Ran}|1", $"{result.End}|{result.Deleted}");
        Assert.AreEqual($"{Undeletable + 1}", string.Join(',', store.Deleted));
    }

    [TestMethod]
    public async Task ACancellationDuringADeleteStopsTheRun()
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded(3, idleDays: Retention + 1);
        using var stop = new CancellationTokenSource();
        store.DeleteFailures[2] = () =>
        {
            stop.Cancel();
            return new OperationCanceledException(stop.Token);
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => Worker(time, store, new FakeJobLeaseStore()).RunAsync(Retention, TestLeases.Timing, stop.Token));

        Assert.AreEqual("1", string.Join(',', store.Deleted));
    }

    [TestMethod]
    public async Task ALeaseLostDuringADeleteStopsTheRun()
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded(3, idleDays: Retention + 1);
        store.DeleteFailures[2] = () => new DomainException(JobLease.LostCode, DomainErrorKind.Conflict, "Lost.");

        var result = await Worker(time, store, new FakeJobLeaseStore()).RunAsync(Retention, TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual($"{LeasedPassEnd.LeaseLost}|1", $"{result.End}|{result.Deleted}");
        Assert.AreEqual("1", string.Join(',', store.Deleted));
    }

    [TestMethod]
    public async Task AConversationIdleForLessThanTheRetentionIsKept()
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded(1, idleDays: Retention - 1);

        var result = await Worker(time, store, new FakeJobLeaseStore()).RunAsync(Retention, TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual(0, result.Deleted);
        Assert.IsEmpty(store.Deleted);
    }

    [TestMethod]
    public async Task ARunSkipsWhileAnotherProcessHoldsTheRetentionLease()
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded(2, idleDays: Retention + 1);
        var leases = new FakeJobLeaseStore();
        await TestLeases.For(time, leases).TryAcquireAsync(TranscriptRetentionWorker.LeaseName, Guid.NewGuid(), TimeSpan.FromMinutes(5), TestContext.CancellationToken);

        var result = await Worker(time, store, leases).RunAsync(Retention, TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual($"{LeasedPassEnd.LeaseHeldElsewhere}|0", $"{result.End}|{result.Deleted}");
        Assert.IsEmpty(store.Deleted);
    }

    [TestMethod]
    public async Task ARunThatLosesItsLeaseStopsBeforeItsNextDeletion()
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded(5, idleDays: Retention + 1);
        var leases = new FakeJobLeaseStore();
        store.AfterDelete = _ =>
        {
            time.Advance(TestLeases.Timing.RenewAfter);
            leases.TakeOver(TranscriptRetentionWorker.LeaseName);
        };

        var result = await Worker(time, store, leases).RunAsync(Retention, TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual($"{LeasedPassEnd.LeaseLost}|1", $"{result.End}|{result.Deleted}");
        Assert.ContainsSingle(store.Deleted);
        Assert.AreEqual(Now + TestLeases.Timing.RenewAfter, time.GetUtcNow());
    }

    [TestMethod]
    [DataRow(Conversation.MinimumRetentionDays - 1)]
    [DataRow(0)]
    [DataRow(-1)]
    public async Task ARetentionUnderNinetyDaysIsRefusedBeforeAnythingIsDeleted(int retentionDays)
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded(1, idleDays: 1000);
        var leases = new FakeJobLeaseStore();

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => Worker(time, store, leases).RunAsync(retentionDays, TestLeases.Timing, TestContext.CancellationToken));
        var refusedDirectly = await Assert.ThrowsExactlyAsync<DomainException>(() => new TranscriptRetention(store, time).DeleteAsync(1, retentionDays, TestContext.CancellationToken));

        Assert.AreEqual($"{ConversationErrorCodes.RetentionOutOfRange}|{ConversationErrorCodes.RetentionOutOfRange}", $"{refused.Code}|{refusedDirectly.Code}");
        Assert.IsEmpty(store.Deleted);
        Assert.IsNull(leases.Row(TranscriptRetentionWorker.LeaseName), "Refused before the lease was taken.");
    }

    [TestMethod]
    public async Task TheRetentionCutOffComesFromTheTimeProvider()
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded(1, idleDays: Retention - 1);
        time.Advance(TimeSpan.FromDays(2));

        var result = await Worker(time, store, new FakeJobLeaseStore()).RunAsync(Retention, TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual(1, result.Deleted);
    }

    private static FakeConversationStore Seeded(int count, int idleDays)
    {
        var store = new FakeConversationStore();
        for (var i = 0; i < count; i++)
        {
            store.Add(Conversation.Start(Guid.NewGuid(), ownerUserId: 1, Now.AddDays(-idleDays)));
        }

        return store;
    }

    private static TranscriptRetentionWorker Worker(FakeTimeProvider time, FakeConversationStore store, FakeJobLeaseStore leases, RecordingLogger<TranscriptRetentionWorker>? logger = null) =>
        new(new FakeOperationRunner(new TranscriptRetention(store, time), new JobLeases(leases, leases, time)), time, logger ?? new RecordingLogger<TranscriptRetentionWorker>());

    private static object? Value((LogLevel Level, IReadOnlyList<KeyValuePair<string, object?>> State, Exception? Exception) entry, string key) =>
        entry.State.Single(p => p.Key == key).Value;
}
