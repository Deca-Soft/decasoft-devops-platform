using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Notifications;

[TestClass]
public sealed class NotificationCleanupTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 3, 0, 0, TimeSpan.Zero);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AReadNotificationGoesThirtyDaysAfterItWasReadAndAnUnreadOneNinetyDaysAfterItWasMade()
    {
        var time = new FakeTimeProvider(Now);
        var store = new ExpiringStore();
        var readLongAgo = store.Seed(createdAgo: TimeSpan.FromDays(40), readAgo: TimeSpan.FromDays(30) + TimeSpan.FromSeconds(1));
        var readLately = store.Seed(createdAgo: TimeSpan.FromDays(200), readAgo: TimeSpan.FromDays(30) - TimeSpan.FromSeconds(1));
        var unreadOld = store.Seed(createdAgo: TimeSpan.FromDays(90) + TimeSpan.FromSeconds(1), readAgo: null);
        var unreadYoung = store.Seed(createdAgo: TimeSpan.FromDays(90) - TimeSpan.FromSeconds(1), readAgo: null);

        var deleted = await new NotificationRetention(store, time).DeleteBatchAsync(NotificationCleanupWorker.BatchSize, TestContext.CancellationToken);

        Assert.AreEqual(2, deleted);
        CollectionAssert.AreEquivalent(new[] { readLately, unreadYoung }, store.Ids.ToArray());
        Assert.IsFalse(store.Ids.Contains(readLongAgo) || store.Ids.Contains(unreadOld));
    }

    [TestMethod]
    public async Task APassDeletesBatchByBatchUnderItsOwnLeaseUntilABatchComesBackShortAndReleasesIt()
    {
        var time = new FakeTimeProvider(Now);
        var store = new ExpiringStore();
        for (var i = 0; i < (2 * NotificationCleanupWorker.BatchSize) + 500; i++)
        {
            store.Seed(createdAgo: TimeSpan.FromDays(100), readAgo: null);
        }

        var leases = new FakeJobLeaseStore();
        var result = await Worker(time, store, leases).RunAsync(TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual($"{NotificationCleanupEnd.Ran}|{(2 * NotificationCleanupWorker.BatchSize) + 500}", $"{result.End}|{result.Deleted}");
        Assert.AreEqual("1000,1000,500", string.Join(',', store.Batches));
        Assert.AreEqual(Now, leases.Row(NotificationCleanupWorker.LeaseName)!.Value.ExpiresAtUtc, "Released at the end of the pass.");
    }

    [TestMethod]
    public async Task APassStopsAtItsBatchCapEvenWhenMoreAreLeft()
    {
        var time = new FakeTimeProvider(Now);
        var store = new ExpiringStore { AlwaysFull = true };

        var result = await Worker(time, store, new FakeJobLeaseStore()).RunAsync(TestLeases.Timing, TestContext.CancellationToken);

        Assert.HasCount(NotificationCleanupWorker.MaxBatchesPerPass, store.Batches);
        Assert.AreEqual(NotificationCleanupWorker.MaxBatchesPerPass * NotificationCleanupWorker.BatchSize, result.Deleted);
    }

    [TestMethod]
    public async Task APassSkipsWhileAnotherProcessHoldsTheCleanupLeaseAndTheInventoryLeaseDoesNotStopIt()
    {
        var time = new FakeTimeProvider(Now);
        var store = new ExpiringStore();
        store.Seed(createdAgo: TimeSpan.FromDays(100), readAgo: null);
        var leases = new FakeJobLeaseStore();
        await TestLeases.For(time, leases).TryAcquireAsync("inventory-sync", Guid.NewGuid(), TimeSpan.FromMinutes(5), TestContext.CancellationToken);
        var withInventoryHeld = await Worker(time, store, leases).RunAsync(TestLeases.Timing, TestContext.CancellationToken);
        store.Seed(createdAgo: TimeSpan.FromDays(100), readAgo: null);
        await TestLeases.For(time, leases).TryAcquireAsync(NotificationCleanupWorker.LeaseName, Guid.NewGuid(), TimeSpan.FromMinutes(5), TestContext.CancellationToken);

        var skipped = await Worker(time, store, leases).RunAsync(TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual($"{NotificationCleanupEnd.Ran}|1", $"{withInventoryHeld.End}|{withInventoryHeld.Deleted}");
        Assert.AreEqual($"{NotificationCleanupEnd.LeaseHeldElsewhere}|0", $"{skipped.End}|{skipped.Deleted}");
        Assert.ContainsSingle(store.Ids, "The held lease kept the pass from deleting.");
    }

    [TestMethod]
    public async Task APassThatLosesItsLeaseStopsBeforeItsNextBatch()
    {
        var time = new FakeTimeProvider(Now);
        var leases = new FakeJobLeaseStore();
        var store = new ExpiringStore { AlwaysFull = true };
        store.AfterBatch = () =>
        {
            time.Advance(TestLeases.Timing.RenewAfter);
            leases.TakeOver(NotificationCleanupWorker.LeaseName);
        };

        var result = await Worker(time, store, leases).RunAsync(TestLeases.Timing, TestContext.CancellationToken);

        Assert.AreEqual($"{NotificationCleanupEnd.LeaseLost}|{NotificationCleanupWorker.BatchSize}", $"{result.End}|{result.Deleted}");
        Assert.ContainsSingle(store.Batches);
    }

    private static NotificationCleanupWorker Worker(FakeTimeProvider time, ExpiringStore store, FakeJobLeaseStore leases) =>
        new(new FakeOperationRunner(new NotificationRetention(store, time), new JobLeases(leases, leases, time)), time, new RecordingLogger<NotificationCleanupWorker>());

    /// <summary>The rows the cleanup deletes, kept as the SQL repository's statement would: the oldest first, at most a batch.</summary>
    private sealed class ExpiringStore : INotificationRepository
    {
        private readonly List<(int Id, DateTimeOffset CreatedAtUtc, DateTimeOffset? ReadAtUtc)> _rows = [];

        public bool AlwaysFull { get; init; }

        public Action? AfterBatch { get; set; }

        public List<int> Batches { get; } = [];

        public IEnumerable<int> Ids => _rows.Select(r => r.Id);

        public int Seed(TimeSpan createdAgo, TimeSpan? readAgo)
        {
            var id = _rows.Count == 0 ? 1 : _rows[^1].Id + 1;
            _rows.Add((id, Now - createdAgo, readAgo is { } ago ? Now - ago : null));
            return id;
        }

        public Task<int> DeleteExpiredAsync(DateTimeOffset readBeforeUtc, DateTimeOffset createdBeforeUtc, int maxCount, CancellationToken cancellationToken)
        {
            var deleted = maxCount;
            if (!AlwaysFull)
            {
                var expired = _rows
                    .Where(r => (r.ReadAtUtc is { } read && read < readBeforeUtc) || (r.ReadAtUtc is null && r.CreatedAtUtc < createdBeforeUtc))
                    .Take(maxCount)
                    .Select(r => r.Id)
                    .ToHashSet();
                deleted = _rows.RemoveAll(r => expired.Contains(r.Id));
            }

            Batches.Add(deleted);
            AfterBatch?.Invoke();
            return Task.FromResult(deleted);
        }

        public void Add(Notification notification) => throw new NotSupportedException();

        public Task<IReadOnlyList<TResult>> ListLatestVisibleAsync<TResult>(
            int recipientUserId, RequestScope scope, bool withApprovalItems, Expression<Func<Notification, TResult>> selector, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> CountUnreadVisibleAsync(int recipientUserId, RequestScope scope, bool withApprovalItems, int upTo, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> MarkReadAsync(int notificationId, int recipientUserId, DateTimeOffset readAtUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> MarkAllReadAsync(int recipientUserId, int upToNotificationId, DateTimeOffset readAtUtc, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<int>> ListRecipientsOfSourceAsync(NotificationSource sourceKind, int sourceId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<int>> ListRecipientsOfRequestAsync(int changeRequestId, NotificationType type, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
