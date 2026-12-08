using Decasoft.DevOpsPlatform.Application.Requests;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// The bells' channel of the same notifier: request pages never hear it, and bells hear nothing else.
public sealed partial class RequestEventNotifierTests
{
    [TestMethod]
    public void NotificationChangesReachTheBellsOnlyAndRequestEventsReachThePagesOnly()
    {
        var notifier = new RequestEventNotifier(_logger);
        var page = new List<RequestEvent>();
        var bell = new List<IReadOnlyList<int>>();
        using var pageSubscription = notifier.Events.Subscribe(page.Add);
        using var bellSubscription = notifier.Events.SubscribeToNotifications(bell.Add);

        notifier.PublishNotificationsChanged([4, 9, 4]);
        notifier.PublishRequestChanged(changeRequestId: 5, version: 7, requesterUserId: 3);

        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, 5, 7, 3), Assert.ContainsSingle(page));
        Assert.AreEqual("4,9", string.Join(',', Assert.ContainsSingle(bell)), "Each person once.");
    }

    [TestMethod]
    public void NobodyNamedPublishesNothingAndAClosedBellHearsNothingMore()
    {
        var notifier = new RequestEventNotifier(_logger);
        var bell = new List<IReadOnlyList<int>>();
        var before = notifier.SubscriberCount;
        var subscription = notifier.Events.SubscribeToNotifications(bell.Add);

        notifier.PublishNotificationsChanged([]);
        subscription.Dispose();
        notifier.PublishNotificationsChanged([4]);

        Assert.IsEmpty(bell);
        Assert.AreEqual(before, notifier.SubscriberCount);
    }

    [TestMethod]
    public void ABellWhoseHandlerThrowsKeepsNeitherTheCommandNorTheOtherBellsFromHearing()
    {
        var notifier = new RequestEventNotifier(_logger);
        var other = new List<IReadOnlyList<int>>();
        using var failing = notifier.Events.SubscribeToNotifications(_ => throw new InvalidOperationException("closed circuit"));
        using var listening = notifier.Events.SubscribeToNotifications(other.Add);

        notifier.PublishNotificationsChanged([4]);

        Assert.ContainsSingle(other);
        Assert.ContainsSingle(_logger.Entries);
    }
}
