using Decasoft.DevOpsPlatform.Application.Inventory;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class InventoryRunNotifierTests
{
    private readonly RecordingLogger<InventoryRunNotifier> _logger = new();

    [TestMethod]
    public void EachRunEndReachesEverySubscriberWithAHigherNumber()
    {
        var notifier = new InventoryRunNotifier(_logger);
        var first = new List<long>();
        var second = new List<long>();
        using var one = notifier.Subscribe(first.Add);
        using var two = notifier.Subscribe(second.Add);

        notifier.PublishRunEnded();
        notifier.PublishRunEnded();

        CollectionAssert.AreEqual(new long[] { 1, 2 }, first);
        CollectionAssert.AreEqual(new long[] { 1, 2 }, second);
        Assert.AreEqual(2, notifier.LatestRunEnd);
    }

    [TestMethod]
    public void AHandlerThatThrowsIsLoggedByTypeAndTheOthersStillHearTheRunEnd()
    {
        var notifier = new InventoryRunNotifier(_logger);
        var heard = new List<long>();
        using var failing = notifier.Subscribe(_ => throw new InvalidOperationException("The circuit is gone: Server=sql-secret"));
        using var listening = notifier.Subscribe(heard.Add);

        notifier.PublishRunEnded();

        CollectionAssert.AreEqual(new long[] { 1 }, heard);
        var entry = Assert.ContainsSingle(_logger.Entries);
        Assert.AreEqual(LogLevel.Warning, entry.Level);
        Assert.IsNull(entry.Exception, "The exception's message could carry what the page was doing; only its type is logged.");
        Assert.Contains(new KeyValuePair<string, object?>("ErrorType", nameof(InvalidOperationException)), entry.State);
    }

    [TestMethod]
    public void ADisposedSubscriptionHearsNothingMoreAndDisposingItTwiceRemovesNoOtherSubscriber()
    {
        var notifier = new InventoryRunNotifier(_logger);
        var gone = new List<long>();
        var staying = new List<long>();
        var subscription = notifier.Subscribe(gone.Add);
        using var other = notifier.Subscribe(staying.Add);

        subscription.Dispose();
        subscription.Dispose();
        notifier.PublishRunEnded();

        Assert.IsEmpty(gone);
        CollectionAssert.AreEqual(new long[] { 1 }, staying);
        Assert.AreEqual(1, notifier.SubscriberCount);
    }

    [TestMethod]
    public void TheSameHandlerSubscribedTwiceIsRemovedOnlyByItsOwnSubscription()
    {
        var notifier = new InventoryRunNotifier(_logger);
        var heard = new List<long>();
        Action<long> handler = heard.Add;
        var first = notifier.Subscribe(handler);
        using var second = notifier.Subscribe(handler);

        first.Dispose();
        notifier.PublishRunEnded();

        CollectionAssert.AreEqual(new long[] { 1 }, heard);
    }

    [TestMethod]
    public void AHandlerUnsubscribingWhileARunEndIsDeliveredDoesNotDisturbTheDelivery()
    {
        var notifier = new InventoryRunNotifier(_logger);
        var heard = new List<long>();
        IDisposable? self = null;
        self = notifier.Subscribe(_ => self!.Dispose());
        using var other = notifier.Subscribe(heard.Add);

        notifier.PublishRunEnded();

        CollectionAssert.AreEqual(new long[] { 1 }, heard);
        Assert.AreEqual(1, notifier.SubscriberCount);
        Assert.IsEmpty(_logger.Entries);
    }
}
