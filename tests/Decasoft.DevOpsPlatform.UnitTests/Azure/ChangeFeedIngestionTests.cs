using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Changes;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class ChangeFeedIngestionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);

    private static readonly Guid DeliveryPrincipal = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private const string QueueAccount = "stqueue";

    [TestMethod]
    public async Task RecordsNewChangesAndThenRemovesTheirMessages()
    {
        var feed = new FakeFeed(Message("m1", Change("e1")), Message("m2", Change("e2")));
        var store = new FakeStore();

        var result = await Ingestion(feed, store).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(2, 2, 0, 0, 0), result);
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

        Assert.AreEqual(new ChangeIngestionResult(2, 1, 1, 0, 0), result);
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

        Assert.AreEqual(new ChangeIngestionResult(1, 0, 1, 0, 0), result);
        Assert.AreEqual("m1", string.Join(',', feed.Completed));
    }

    [TestMethod]
    public async Task UnreadableMessagesGoToThePoisonQueue()
    {
        var feed = new FakeFeed(Message("m1", change: null), Message("m2", Change("e2")));
        var store = new FakeStore();

        var result = await Ingestion(feed, store).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(2, 1, 0, 1, 0), result);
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

    [TestMethod]
    public async Task ListAccountSasByTheDeliveryPrincipalIsRemovedFromTheQueueWithoutARecord()
    {
        var feed = new FakeFeed(Message("m1", SasListing("e1", DeliveryPrincipal)), Message("m2", Change("e2")));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, Rule()).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(2, 1, 0, 0, 1), result);
        Assert.AreEqual("e2", string.Join(',', store.Saved.Select(r => r.EventId)));
        Assert.AreEqual("m1,m2", string.Join(',', feed.Completed));
        Assert.IsEmpty(feed.Poisoned, "Noise is a readable event: completed, never poisoned.");
    }

    [TestMethod]
    [DataRow("microsoft.storage/storageaccounts/listaccountsas/action")]
    [DataRow("MICROSOFT.STORAGE/STORAGEACCOUNTS/LISTACCOUNTSAS/ACTION")]
    [DataRow("Microsoft.Storage/storageAccounts/ListAccountSas/action")]
    public async Task TheNoiseOperationMatchesWhateverCasingAzureSends(string operationName)
    {
        var feed = new FakeFeed(Message("m1", SasListing("e1", DeliveryPrincipal) with { OperationName = operationName }));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, Rule()).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(1, result.Discarded);
        Assert.IsEmpty(store.Saved);
    }

    [TestMethod]
    public async Task ListAccountSasByAnyOtherCallerIsRecorded()
    {
        var feed = new FakeFeed(
            Message("m1", SasListing("e1", Guid.Parse("22222222-2222-2222-2222-222222222222"))),
            Message("m2", SasListing("e2", callerPrincipalId: null)));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, Rule()).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(2, 2, 0, 0, 0), result);
        Assert.AreEqual("e1,e2", string.Join(',', store.Saved.Select(r => r.EventId)));
    }

    [TestMethod]
    [DataRow("Microsoft.Resources.ResourceActionSuccess", "Microsoft.Web/sites/config/list/action")]
    [DataRow("Microsoft.Resources.ResourceActionSuccess", "Microsoft.Storage/storageAccounts/listKeys/action")]
    [DataRow("Microsoft.Resources.ResourceWriteSuccess", "Microsoft.Storage/storageAccounts/write")]
    [DataRow("Microsoft.Resources.ResourceDeleteSuccess", "Microsoft.Storage/storageAccounts/delete")]
    public async Task EveryOtherOperationByTheDeliveryPrincipalIsStillRecorded(string eventType, string operationName)
    {
        var change = SasListing("e1", DeliveryPrincipal) with { EventType = eventType, OperationName = operationName };
        var feed = new FakeFeed(Message("m1", change));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, Rule()).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(1, 1, 0, 0, 0), result);
        Assert.AreEqual(operationName, store.Saved.Single().OperationName);
    }

    [TestMethod]
    public async Task WithNoDeliveryPrincipalConfiguredNothingIsDiscarded()
    {
        var feed = new FakeFeed(Message("m1", SasListing("e1", DeliveryPrincipal)));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, ChangeNoiseRule.None).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(1, 1, 0, 0, 0), result);
        Assert.HasCount(1, store.Saved);
    }

    [TestMethod]
    public async Task ADiscardedMessageIsLoggedByIdAndOperationOnly()
    {
        var feed = new FakeFeed(Message("m1", SasListing("e1", DeliveryPrincipal)));
        var store = new FakeStore();
        var logger = new ListLogger();

        await new ChangeFeedIngestion(feed, store, store, Rule(), new FakeTimeProvider(Now), logger)
            .IngestBatchAsync(32, CancellationToken.None);

        var entry = logger.Entries.Single();
        Assert.AreEqual(
            "MessageId=m1;OperationName=Microsoft.Storage/storageAccounts/listAccountSas/action;{OriginalFormat}",
            string.Join(';', entry.Select(pair => pair.Key == "{OriginalFormat}" ? pair.Key : $"{pair.Key}={pair.Value}")),
            "Nothing from the body or the caller goes into the log.");
    }

    [TestMethod]
    public void AnEmptyDeliveryPrincipalIsRefused()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new ChangeNoiseRule(Guid.Empty, QueueAccount));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(" ")]
    public void ADeliveryPrincipalWithoutTheQueueAccountIsRefused(string? queueStorageAccount)
    {
        Assert.ThrowsExactly<ArgumentException>(() => new ChangeNoiseRule(DeliveryPrincipal, queueStorageAccount));
    }

    [TestMethod]
    [DataRow("User")]
    [DataRow("Group")]
    [DataRow(null)]
    public async Task TheDeliveryPrincipalIdWithAnyTypeButServicePrincipalIsRecorded(string? principalType)
    {
        var feed = new FakeFeed(Message("m1", SasListing("e1", DeliveryPrincipal) with { CallerPrincipalType = principalType }));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, Rule()).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(1, 1, 0, 0, 0), result);
    }

    [TestMethod]
    public async Task ThePrincipalTypeMatchesWhateverCasingAzureSends()
    {
        var feed = new FakeFeed(Message("m1", SasListing("e1", DeliveryPrincipal) with { CallerPrincipalType = "servicePRINCIPAL" }));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, Rule()).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(1, result.Discarded);
    }

    [TestMethod]
    [DataRow("Microsoft.Resources.ResourceActionFailure", "Failed")]
    [DataRow("Microsoft.Resources.ResourceActionCancel", "Canceled")]
    [DataRow("Microsoft.Resources.ResourceActionSuccess", "Failed")]
    [DataRow("Microsoft.Resources.ResourceActionFailure", "Succeeded")]
    public async Task ASasListingThatDidNotSucceedIsRecorded(string eventType, string status)
    {
        var feed = new FakeFeed(Message("m1", SasListing("e1", DeliveryPrincipal) with { EventType = eventType, Status = status }));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, Rule()).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(1, 1, 0, 0, 0), result);
    }

    [TestMethod]
    [DataRow("/subscriptions/s/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/stother")]
    [DataRow("/subscriptions/s/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/stqueue2")]
    [DataRow("/subscriptions/s/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/xstqueue")]
    [DataRow("/subscriptions/s/resourceGroups/rg/providers/Contoso.Storage/storageAccounts/stqueue")]
    [DataRow("/subscriptions/s/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/stqueue/blobServices/default")]
    public async Task ASasListingOnAnyOtherAccountIsRecorded(string resourceUri)
    {
        var feed = new FakeFeed(Message("m1", SasListing("e1", DeliveryPrincipal) with { ResourceUri = resourceUri }));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, Rule()).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(1, 1, 0, 0, 0), result);
    }

    [TestMethod]
    public async Task TheQueueAccountMatchesWhateverCasingAzureSends()
    {
        var change = SasListing("e1", DeliveryPrincipal) with
        {
            ResourceUri = "/SUBSCRIPTIONS/s/resourcegroups/RG/providers/microsoft.storage/STORAGEACCOUNTS/StQueue",
        };
        var feed = new FakeFeed(Message("m1", change));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, Rule()).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(1, result.Discarded);
    }

    [TestMethod]
    public async Task ATokenObjectIdOtherThanTheDeliveryPrincipalIsRecorded()
    {
        // The evidence names the role assignment's principal; oid names who actually called.
        var change = SasListing("e1", DeliveryPrincipal) with { CallerObjectId = Guid.Parse("33333333-3333-3333-3333-333333333333") };
        var feed = new FakeFeed(Message("m1", change));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, Rule()).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(new ChangeIngestionResult(1, 1, 0, 0, 0), result);
    }

    [TestMethod]
    public async Task ATokenObjectIdEqualToTheDeliveryPrincipalIsDiscarded()
    {
        var feed = new FakeFeed(Message("m1", SasListing("e1", DeliveryPrincipal) with { CallerObjectId = DeliveryPrincipal }));
        var store = new FakeStore();

        var result = await Ingestion(feed, store, Rule()).IngestBatchAsync(32, CancellationToken.None);

        Assert.AreEqual(1, result.Discarded);
    }

    private static ChangeNoiseRule Rule() => new(DeliveryPrincipal, QueueAccount);

    private static ChangeFeedIngestion Ingestion(FakeFeed feed, FakeStore store, ChangeNoiseRule? noise = null) =>
        new(feed, store, store, noise ?? ChangeNoiseRule.None, new FakeTimeProvider(Now), NullLogger<ChangeFeedIngestion>.Instance);

    private static ResourceChange Change(string eventId) =>
        new("/subscriptions/s/resourceGroups/rg", eventId, "Microsoft.Resources.ResourceWriteSuccess",
            "Microsoft.Storage/storageAccounts/write", "/subscriptions/s/resourceGroups/rg/providers/x/y", "Succeeded",
            Now.AddMinutes(-1), Guid.NewGuid(), "User", null);

    private static ResourceChange SasListing(string eventId, Guid? callerPrincipalId) =>
        new("/subscriptions/s/resourceGroups/rg", eventId, "Microsoft.Resources.ResourceActionSuccess",
            ChangeNoiseRule.ListAccountSasOperation, $"/subscriptions/s/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/{QueueAccount}",
            "Succeeded", Now.AddMinutes(-1), callerPrincipalId, "ServicePrincipal", null);

    private sealed class ListLogger : ILogger<ChangeFeedIngestion>
    {
        public List<IReadOnlyList<KeyValuePair<string, object?>>> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(state as IReadOnlyList<KeyValuePair<string, object?>> ?? []);
    }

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
}
