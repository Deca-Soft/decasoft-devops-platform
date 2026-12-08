using System.Collections.Immutable;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// The request and notification services and the preview job publish here; each open request page, request list and
/// notification bell of this process subscribes through <see cref="Events"/>. Publishing calls the handlers in turn and never
/// waits for a circuit, and a handler that throws neither fails the command nor keeps the others from hearing it.
/// </summary>
public sealed partial class RequestEventNotifier : IRequestEventPublisher
{
    private readonly ILogger<RequestEventNotifier> _logger;
    private readonly Lock _lock = new();
    private ImmutableArray<Subscription<RequestEvent>> _subscriptions = [];
    private ImmutableArray<Subscription<IReadOnlyList<int>>> _notificationSubscriptions = [];

    public RequestEventNotifier(ILogger<RequestEventNotifier> logger)
    {
        _logger = logger;
        Events = new ReadSide(this);
    }

    /// <summary>What pages are given: a separate object, so a page can't cast it back to the publisher.</summary>
    public IRequestEvents Events { get; }

    public int SubscriberCount
    {
        get
        {
            lock (_lock)
            {
                return _subscriptions.Length + _notificationSubscriptions.Length;
            }
        }
    }

    public void PublishPreviewFinished(int changeRequestId) =>
        Publish(new RequestEvent(RequestEventKind.PreviewFinished, changeRequestId, Version: null, RequesterUserId: null));

    public void PublishVerificationChanged(int changeRequestId) =>
        Publish(new RequestEvent(RequestEventKind.VerificationChanged, changeRequestId, Version: null, RequesterUserId: null));

    public void PublishRequestChanged(int changeRequestId, int version, int requesterUserId) =>
        Publish(new RequestEvent(RequestEventKind.RequestChanged, changeRequestId, version, requesterUserId));

    public void PublishNotificationsChanged(IReadOnlyCollection<int> recipientUserIds)
    {
        ArgumentNullException.ThrowIfNull(recipientUserIds);
        if (recipientUserIds.Count == 0)
        {
            return;
        }

        IReadOnlyList<int> recipients = [.. recipientUserIds.Distinct()];
        ImmutableArray<Subscription<IReadOnlyList<int>>> subscriptions;
        lock (_lock)
        {
            subscriptions = _notificationSubscriptions;
        }

        Call(subscriptions, recipients);
    }

    private void Publish(RequestEvent requestEvent)
    {
        ImmutableArray<Subscription<RequestEvent>> subscriptions;
        lock (_lock)
        {
            subscriptions = _subscriptions;
        }

        Call(subscriptions, requestEvent);
    }

    private void Call<T>(ImmutableArray<Subscription<T>> subscriptions, T published)
    {
        foreach (var subscription in subscriptions)
        {
            try
            {
                subscription.OnEvent(published);
            }
#pragma warning disable CA1031 // A page's failure must never reach the command or the job, nor stop the other pages hearing it.
            catch (Exception error)
#pragma warning restore CA1031
            {
                LogHandlerFailed(_logger, error.GetType().Name);
            }
        }
    }

    private void Change(Action change)
    {
        lock (_lock)
        {
            change();
        }
    }

    private sealed class ReadSide(RequestEventNotifier notifier) : IRequestEvents
    {
        public IDisposable Subscribe(Action<RequestEvent> onEvent)
        {
            ArgumentNullException.ThrowIfNull(onEvent);
            var subscription = new Subscription<RequestEvent>(onEvent, removed => notifier.Change(() => notifier._subscriptions = notifier._subscriptions.Remove(removed)));
            notifier.Change(() => notifier._subscriptions = notifier._subscriptions.Add(subscription));
            return subscription;
        }

        public IDisposable SubscribeToNotifications(Action<IReadOnlyList<int>> onChanged)
        {
            ArgumentNullException.ThrowIfNull(onChanged);
            var subscription = new Subscription<IReadOnlyList<int>>(
                onChanged, removed => notifier.Change(() => notifier._notificationSubscriptions = notifier._notificationSubscriptions.Remove(removed)));
            notifier.Change(() => notifier._notificationSubscriptions = notifier._notificationSubscriptions.Add(subscription));
            return subscription;
        }
    }

    // A class, not the delegate itself: the same handler subscribed twice is removed only by its own subscription.
    private sealed class Subscription<T>(Action<T> onEvent, Action<Subscription<T>> remove) : IDisposable
    {
        public Action<T> OnEvent { get; } = onEvent;

        public void Dispose() => remove(this);
    }

    // The type only: the message could carry what the page was reading.
    [LoggerMessage(Level = LogLevel.Warning, Message = "A request page's, request list's or bell's event handler failed with {ErrorType}; the command and the other pages are unaffected.")]
    private static partial void LogHandlerFailed(ILogger logger, string errorType);
}
