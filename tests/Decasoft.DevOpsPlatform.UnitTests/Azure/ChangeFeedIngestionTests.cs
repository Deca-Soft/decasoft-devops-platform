using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Changes;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class ChangeFeedIngestionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task RecordsNewChangesAndThenRemovesTheirMessages()
    {
        var feed = new FakeFeed(Message("m1", Change("e1")), Message("m2", Change("e2")));
        var store = new FakeStore();

        var result = await Ingestion(feed, store).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(2, 2, 0, 0), result);
        Assert.AreEqual("e1,e2", string.Join(',', store.Saved.Select(r => r.EventId)));
        Assert.AreEqual("m1,m2", string.Join(',', feed.Completed));
        Assert.IsTrue(store.Saved.All(r => r.ReceivedAtUtc == Now));
    }

    [TestMethod]
    public async Task TheSameEventDeliveredTwiceIsRecordedOnce()
    {
        var feed = new FakeFeed(Message("m1", Change("e1")), Message("m2", Change("e1")));
        var store = new FakeStore();

        var result = await Ingestion(feed, store).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(2, 1, 1, 0), result);
        Assert.HasCount(1, store.Saved);
        Assert.AreEqual("m1,m2", string.Join(',', feed.Completed), "A duplicate is removed from the queue too.");
    }

    [TestMethod]
    public async Task ADuplicateKeyOnSaveCountsAsAlreadyRecorded()
    {
        // Another run (or a retried commit) stored it between the check and the save.
        var feed = new FakeFeed(Message("m1", Change("e1")));
        var store = new FakeStore { FailNextSaveWithDuplicate = true };

        var result = await Ingestion(feed, store).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(1, 0, 1, 0), result);
        Assert.AreEqual("m1", string.Join(',', feed.Completed));
    }

    [TestMethod]
    public async Task UnreadableMessagesGoToThePoisonQueue()
    {
        var feed = new FakeFeed(Message("m1", change: null), Message("m2", Change("e2")));
        var store = new FakeStore();

        var result = await Ingestion(feed, store).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(2, 1, 0, 1), result);
        Assert.AreEqual("m1", string.Join(',', feed.Poisoned));
        Assert.AreEqual("m2", string.Join(',', feed.Completed));
    }

    [TestMethod]
    public async Task AFailedSaveLeavesTheMessageInTheQueueForRetry()
    {
        var feed = new FakeFeed(Message("m1", Change("e1")));
        var store = new FakeStore { FailNextSaveWith = new TimeoutException("database unavailable") };

        await Assert.ThrowsExactlyAsync<TimeoutException>(() => Ingestion(feed, store).IngestBatchAsync(32, CancellationToken.None));

        Assert.IsEmpty(feed.Completed, "Not removed: the queue shows it again after the visibility timeout.");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(33)]
    public async Task BatchSizeFollowsTheQueueLimit(int size)
    {
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => Ingestion(new FakeFeed(), new FakeStore()).IngestBatchAsync(size, CancellationToken.None));
    }

    private static ChangeFeedIngestion Ingestion(FakeFeed feed, FakeStore store) =>
        new(feed, store, store, new FixedTime(Now), NullLogger<ChangeFeedIngestion>.Instance);

    private static ResourceChange Change(string eventId) =>
        new("/subscriptions/s/resourceGroups/rg", eventId, "Microsoft.Resources.ResourceWriteSuccess",
            "Microsoft.Storage/storageAccounts/write", "/subscriptions/s/resourceGroups/rg/providers/x/y", "Succeeded",
            Now.AddMinutes(-1), Guid.NewGuid(), "User");

    private static ChangeFeedMessage Message(string id, ResourceChange? change) =>
        new(id, $"receipt-{id}", 1, change, new byte[] { 1, 2, 3 });

    private sealed class FakeFeed(params ChangeFeedMessage[] messages) : IChangeFeed
    {
        public List<string> Completed { get; } = [];

        public List<string> Poisoned { get; } = [];

        public Task<IReadOnlyList<ChangeFeedMessage>> ReceiveAsync(int maxMessages, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ChangeFeedMessage>>([.. messages.Take(maxMessages)]);

        public Task CompleteAsync(ChangeFeedMessage message, CancellationToken cancellationToken)
        {
            Completed.Add(message.MessageId);
            return Task.CompletedTask;
        }

        public Task MoveToPoisonAsync(ChangeFeedMessage message, CancellationToken cancellationToken)
        {
            Poisoned.Add(message.MessageId);
            return Task.CompletedTask;
        }
    }

    /// <summary>Repository and unit of work over a list, like the real pair over one DbContext.</summary>
    private sealed class FakeStore : IResourceChangeRecordRepository, IUnitOfWork
    {
        private readonly List<ResourceChangeRecord> _pending = [];

        public List<ResourceChangeRecord> Saved { get; } = [];

        public bool FailNextSaveWithDuplicate { get; set; }

        public Exception? FailNextSaveWith { get; set; }

        public Task<bool> ExistsAsync(string eventSource, string eventId, CancellationToken cancellationToken) =>
            Task.FromResult(Saved.Any(r => r.EventSource == eventSource && r.EventId == eventId));

        public void Add(ResourceChangeRecord record) => _pending.Add(record);

        public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
        {
            await operation(cancellationToken);
            await SaveAsync(cancellationToken);
        }

        public Task SaveAsync(CancellationToken cancellationToken)
        {
            if (FailNextSaveWithDuplicate)
            {
                FailNextSaveWithDuplicate = false;
                _pending.Clear();
                throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "duplicate");
            }

            if (FailNextSaveWith is { } error)
            {
                FailNextSaveWith = null;
                throw error;
            }

            Saved.AddRange(_pending);
            _pending.Clear();
            return Task.CompletedTask;
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
