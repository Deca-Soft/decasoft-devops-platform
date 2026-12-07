using System.Collections.Immutable;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>
/// The job publishes every run end here; each open Inventory page of this process subscribes. Publishing calls the handlers
/// in turn and never waits for a circuit, and a handler that throws neither fails the run nor keeps the others from hearing it.
/// </summary>
public sealed partial class InventoryRunNotifier(ILogger<InventoryRunNotifier> logger) : IInventoryRunEvents
{
    private readonly Lock _lock = new();
    private ImmutableArray<Subscription> _subscriptions = [];
    private long _latestRunEnd;

    public long LatestRunEnd => Interlocked.Read(ref _latestRunEnd);

    public int SubscriberCount
    {
        get
        {
            lock (_lock)
            {
                return _subscriptions.Length;
            }
        }
    }

    public IDisposable Subscribe(Action<long> onRunEnded)
    {
        ArgumentNullException.ThrowIfNull(onRunEnded);
        var subscription = new Subscription(this, onRunEnded);
        lock (_lock)
        {
            _subscriptions = _subscriptions.Add(subscription);
        }

        return subscription;
    }

    public void PublishRunEnded()
    {
        var runEnd = Interlocked.Increment(ref _latestRunEnd);
        ImmutableArray<Subscription> subscriptions;
        lock (_lock)
        {
            subscriptions = _subscriptions;
        }

        foreach (var subscription in subscriptions)
        {
            try
            {
                subscription.OnRunEnded(runEnd);
            }
#pragma warning disable CA1031 // A page's failure must never reach the job, nor stop the other pages hearing the run end.
            catch (Exception error)
#pragma warning restore CA1031
            {
                LogHandlerFailed(logger, error.GetType().Name);
            }
        }
    }

    private void Remove(Subscription subscription)
    {
        lock (_lock)
        {
            _subscriptions = _subscriptions.Remove(subscription);
        }
    }

    // A class, not the delegate itself: the same handler subscribed twice is removed only by its own subscription.
    private sealed class Subscription(InventoryRunNotifier notifier, Action<long> onRunEnded) : IDisposable
    {
        public Action<long> OnRunEnded { get; } = onRunEnded;

        public void Dispose() => notifier.Remove(this);
    }

    // The type only: the message could carry what the page was reading.
    [LoggerMessage(Level = LogLevel.Warning, Message = "An Inventory page's run-end handler failed with {ErrorType}; the run and the other pages are unaffected.")]
    private static partial void LogHandlerFailed(ILogger logger, string errorType);
}
