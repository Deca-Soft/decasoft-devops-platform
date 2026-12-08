using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

[TestClass]
public sealed partial class RequestEventNotifierTests
{
    private readonly RecordingLogger<RequestEventNotifier> _logger = new();

    [TestMethod]
    public void EachEventReachesEverySubscriberWithItsIdsAndVersionOnly()
    {
        var notifier = new RequestEventNotifier(_logger);
        var first = new List<RequestEvent>();
        var second = new List<RequestEvent>();
        using var one = notifier.Events.Subscribe(first.Add);
        using var two = notifier.Events.Subscribe(second.Add);

        notifier.PublishRequestChanged(changeRequestId: 5, version: 7, requesterUserId: 3);
        notifier.PublishPreviewFinished(changeRequestId: 6);

        RequestEvent[] expected = [new(RequestEventKind.RequestChanged, 5, 7, 3), new(RequestEventKind.PreviewFinished, 6, null, null)];
        CollectionAssert.AreEqual(expected, first);
        CollectionAssert.AreEqual(expected, second);
    }

    // A component is given the read side only; casting it must not reach the publish methods.
    [TestMethod]
    public void TheReadSideIsNotThePublisher()
    {
        var notifier = new RequestEventNotifier(_logger);

        var events = notifier.Events;

        Assert.IsNotInstanceOfType<IRequestEventPublisher>(events);
        Assert.IsNotInstanceOfType<RequestEventNotifier>(events);
    }

    [TestMethod]
    public void AHandlerThatThrowsIsLoggedByTypeAndTheOthersStillHearTheEvent()
    {
        var notifier = new RequestEventNotifier(_logger);
        var heard = new List<int>();
        using var failing = notifier.Events.Subscribe(_ => throw new InvalidOperationException("The circuit is gone: Server=sql-secret"));
        using var listening = notifier.Events.Subscribe(e => heard.Add(e.ChangeRequestId));

        notifier.PublishPreviewFinished(changeRequestId: 5);

        Assert.AreEqual(5, Assert.ContainsSingle(heard));
        var entry = Assert.ContainsSingle(_logger.Entries);
        Assert.AreEqual(LogLevel.Warning, entry.Level);
        Assert.IsNull(entry.Exception, "The exception's message could carry what the page was doing; only its type is logged.");
        Assert.Contains(new KeyValuePair<string, object?>("ErrorType", nameof(InvalidOperationException)), entry.State);
    }

    [TestMethod]
    public void ADisposedSubscriptionHearsNothingMoreAndDisposingItTwiceRemovesNoOtherSubscriber()
    {
        var notifier = new RequestEventNotifier(_logger);
        var gone = new List<RequestEvent>();
        var staying = new List<int>();
        var subscription = notifier.Events.Subscribe(gone.Add);
        using var other = notifier.Events.Subscribe(e => staying.Add(e.ChangeRequestId));

        subscription.Dispose();
        subscription.Dispose();
        notifier.PublishRequestChanged(changeRequestId: 5, version: 2, requesterUserId: 3);

        Assert.IsEmpty(gone);
        Assert.AreEqual(5, Assert.ContainsSingle(staying));
        Assert.AreEqual(1, notifier.SubscriberCount);
    }

    [TestMethod]
    public void AHandlerUnsubscribingWhileAnEventIsDeliveredDoesNotDisturbTheDelivery()
    {
        var notifier = new RequestEventNotifier(_logger);
        var heard = new List<int>();
        IDisposable? self = null;
        self = notifier.Events.Subscribe(_ => self!.Dispose());
        using var other = notifier.Events.Subscribe(e => heard.Add(e.ChangeRequestId));

        notifier.PublishPreviewFinished(changeRequestId: 5);

        Assert.AreEqual(5, Assert.ContainsSingle(heard));
        Assert.AreEqual(1, notifier.SubscriberCount);
        Assert.IsEmpty(_logger.Entries);
    }
}
