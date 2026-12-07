using System.Collections.Immutable;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>
/// The job publishes every run end here; each open Inventory page of this process subscribes through <see cref="Events"/>.
/// Publishing calls the handlers in turn and never waits for a circuit, and a handler that throws neither fails the run nor
/// keeps the others from hearing it.
/// </summary>
public sealed partial class InventoryRunNotifier : IInventoryRunPublisher
{
    private readonly ILogger<InventoryRunNotifier> _logger;
    private readonly Lock _lock = new();
    private ImmutableArray<Subscription> _subscriptions = [];
    private long _latestRunEnd;

    public InventoryRunNotifier(ILogger<InventoryRunNotifier> logger)
    {
        _logger = logger;
        Events = new ReadSide(this);
    }

    /// <summary>What pages are given: a separate object, so a page can't cast it back to the publisher.</summary>
    public IInventoryRunEvents Events { get; }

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

    public void PublishRunEnded(InventoryRunEndKind kind)
    {
        var runEnd = new InventoryRunEnded(Interlocked.Increment(ref _latestRunEnd), kind);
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
                LogHandlerFailed(_logger, error.GetType().Name);
            }
        }
    }

    private void Add(Subscription subscription)
    {
        lock (_lock)
        {
            _subscriptions = _subscriptions.Add(subscription);
        }
    }

    private void Remove(Subscription subscription)
    {
        lock (_lock)
        {
            _subscriptions = _subscriptions.Remove(subscription);
        }
    }

    private sealed class ReadSide(InventoryRunNotifier notifier) : IInventoryRunEvents
    {
        public long LatestRunEnd => Interlocked.Read(ref notifier._latestRunEnd);

        public IDisposable Subscribe(Action<InventoryRunEnded> onRunEnded)
        {
            ArgumentNullException.ThrowIfNull(onRunEnded);
            var subscription = new Subscription(notifier, onRunEnded);
            notifier.Add(subscription);
            return subscription;
        }
    }

    // A class, not the delegate itself: the same handler subscribed twice is removed only by its own subscription.
    private sealed class Subscription(InventoryRunNotifier notifier, Action<InventoryRunEnded> onRunEnded) : IDisposable
    {
        public Action<InventoryRunEnded> OnRunEnded { get; } = onRunEnded;

        public void Dispose() => notifier.Remove(this);
    }

    // The type only: the message could carry what the page was reading.
    [LoggerMessage(Level = LogLevel.Warning, Message = "An Inventory page's run-end handler failed with {ErrorType}; the run and the other pages are unaffected.")]
    private static partial void LogHandlerFailed(ILogger logger, string errorType);
}
