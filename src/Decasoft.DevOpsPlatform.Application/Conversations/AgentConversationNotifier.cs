using System.Collections.Immutable;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <summary>
/// The Internal Agent API publishes here each time a turn of a conversation is claimed, stores a reply or a tool result, or
/// ends; the owner's open chat in this process subscribes and reads the conversation again (docs/23 §13, pushed over the
/// circuit). Publishing never waits for a circuit, and a handler that throws reaches neither the caller nor the other handlers.
/// </summary>
public sealed partial class AgentConversationNotifier(ILogger<AgentConversationNotifier> logger)
{
    private readonly Lock _lock = new();
    private ImmutableArray<Subscription> _subscriptions = [];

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

    public void Publish(int conversationId)
    {
        ImmutableArray<Subscription> subscriptions;
        lock (_lock)
        {
            subscriptions = _subscriptions;
        }

        foreach (var subscription in subscriptions)
        {
            if (subscription.ConversationId != conversationId)
            {
                continue;
            }

            try
            {
                subscription.OnChanged();
            }
#pragma warning disable CA1031 // A page's failure must never reach the Internal Agent API's answer, nor stop the other pages hearing it.
            catch (Exception error)
#pragma warning restore CA1031
            {
                LogHandlerFailed(logger, error.GetType().Name);
            }
        }
    }

    /// <summary>Calls <paramref name="onChanged"/> after each change of the conversation, until the subscription is disposed.</summary>
    public IDisposable Subscribe(int conversationId, Action onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        var subscription = new Subscription(this, conversationId, onChanged);
        lock (_lock)
        {
            _subscriptions = _subscriptions.Add(subscription);
        }

        return subscription;
    }

    private void Remove(Subscription subscription)
    {
        lock (_lock)
        {
            _subscriptions = _subscriptions.Remove(subscription);
        }
    }

    private sealed class Subscription(AgentConversationNotifier notifier, int conversationId, Action onChanged) : IDisposable
    {
        public int ConversationId { get; } = conversationId;

        public Action OnChanged { get; } = onChanged;

        public void Dispose() => notifier.Remove(this);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A chat page's handler failed with {ErrorType}; the Internal Agent API and the other pages are unaffected.")]
    private static partial void LogHandlerFailed(ILogger logger, string errorType);
}
