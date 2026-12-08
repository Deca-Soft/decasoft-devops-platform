using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

[TestClass]
public sealed class TranscriptRetentionTests
{
    private const int Retention = 365;

    private static readonly DateTimeOffset Now = new(2027, 12, 8, 3, 0, 0, TimeSpan.Zero);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ARunDeletesAtMostTwoHundredConversationsOnePerCallInIdOrder()
    {
        var time = new FakeTimeProvider(Now);
        var store = Seeded(Conversation.RetentionRunMaxCount + 50, idleDays: Retention + 1);
        var calls = 0;
        store.AfterDelete = _ => calls++;

        var result = await Worker(time, store, new FakeJobLeaseStore()).RunAsync(Retention, TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual($"{LeasedPassEnd.Ran}|{Conversation.RetentionRunMaxCount}", $"{result.End}|{result.Deleted}");
        Assert.AreEqual(Conversation.RetentionRunMaxCount, calls, "One procedure call, and so one transaction, per conversation.");
        CollectionAssert.AreEqual(Enumerable.Range(1, Conversation.RetentionRunMaxCount).ToArray(), store.Deleted.ToArray());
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

    private static TranscriptRetentionWorker Worker(FakeTimeProvider time, FakeConversationStore store, FakeJobLeaseStore leases) =>
        new(new FakeOperationRunner(new TranscriptRetention(store, time), new JobLeases(leases, leases, time)), time, new RecordingLogger<TranscriptRetentionWorker>());
}
