using Decasoft.DevOpsPlatform.Application.Inventory;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class InventoryRunNotifierTests
{
    private readonly RecordingLogger<InventoryRunNotifier> _logger = new();

    [TestMethod]
    public void EachRunEndReachesEverySubscriberWithAHigherNumberAndWhetherItRan()
    {
        var notifier = new InventoryRunNotifier(_logger);
        var first = new List<InventoryRunEnded>();
        var second = new List<InventoryRunEnded>();
        using var one = notifier.Events.Subscribe(first.Add);
        using var two = notifier.Events.Subscribe(second.Add);

        notifier.PublishRunEnded(InventoryRunEndKind.Ran);
        notifier.PublishRunEnded(InventoryRunEndKind.CouldNotRun);

        InventoryRunEnded[] expected = [new(1, InventoryRunEndKind.Ran), new(2, InventoryRunEndKind.CouldNotRun)];
        CollectionAssert.AreEqual(expected, first);
        CollectionAssert.AreEqual(expected, second);
        Assert.AreEqual(2, notifier.Events.LatestRunEnd);
    }

    // A component is given the read side only; casting it must not reach the publish method.
    [TestMethod]
    public void TheReadSideIsNotThePublisher()
    {
        var notifier = new InventoryRunNotifier(_logger);

        var events = notifier.Events;

        Assert.IsNotInstanceOfType<IInventoryRunPublisher>(events);
        Assert.IsNotInstanceOfType<InventoryRunNotifier>(events);
    }

    [TestMethod]
    public void AHandlerThatThrowsIsLoggedByTypeAndTheOthersStillHearTheRunEnd()
    {
        var notifier = new InventoryRunNotifier(_logger);
        var heard = new List<long>();
        using var failing = notifier.Events.Subscribe(_ => throw new InvalidOperationException("The circuit is gone: Server=sql-secret"));
        using var listening = notifier.Events.Subscribe(runEnd => heard.Add(runEnd.Number));

        notifier.PublishRunEnded(InventoryRunEndKind.Ran);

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
        var gone = new List<InventoryRunEnded>();
        var staying = new List<long>();
        var subscription = notifier.Events.Subscribe(gone.Add);
        using var other = notifier.Events.Subscribe(runEnd => staying.Add(runEnd.Number));

        subscription.Dispose();
        subscription.Dispose();
        notifier.PublishRunEnded(InventoryRunEndKind.Ran);

        Assert.IsEmpty(gone);
        CollectionAssert.AreEqual(new long[] { 1 }, staying);
        Assert.AreEqual(1, notifier.SubscriberCount);
    }

    [TestMethod]
    public void TheSameHandlerSubscribedTwiceIsRemovedOnlyByItsOwnSubscription()
    {
        var notifier = new InventoryRunNotifier(_logger);
        var heard = new List<long>();
        Action<InventoryRunEnded> handler = runEnd => heard.Add(runEnd.Number);
        var first = notifier.Events.Subscribe(handler);
        using var second = notifier.Events.Subscribe(handler);

        first.Dispose();
        notifier.PublishRunEnded(InventoryRunEndKind.Ran);

        CollectionAssert.AreEqual(new long[] { 1 }, heard);
    }

    [TestMethod]
    public void AHandlerUnsubscribingWhileARunEndIsDeliveredDoesNotDisturbTheDelivery()
    {
        var notifier = new InventoryRunNotifier(_logger);
        var heard = new List<long>();
        IDisposable? self = null;
        self = notifier.Events.Subscribe(_ => self!.Dispose());
        using var other = notifier.Events.Subscribe(runEnd => heard.Add(runEnd.Number));

        notifier.PublishRunEnded(InventoryRunEndKind.Ran);

        CollectionAssert.AreEqual(new long[] { 1 }, heard);
        Assert.AreEqual(1, notifier.SubscriberCount);
        Assert.IsEmpty(_logger.Entries);
    }
}
