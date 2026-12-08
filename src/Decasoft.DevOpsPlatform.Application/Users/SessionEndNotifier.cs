using System.Collections.Immutable;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Users;

public enum SessionEndReason
{
    SignedOut,
    EntraRefused,
}

/// <summary>Every session of <paramref name="UserId"/> issued at or before <paramref name="RevokedAtUtc"/> ended.</summary>
public sealed record SessionsRevoked(int UserId, DateTimeOffset RevokedAtUtc, SessionEndReason Reason);

public sealed partial class SessionEndNotifier(ILogger<SessionEndNotifier> logger)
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

    public IDisposable Subscribe(Action<SessionsRevoked> onRevoked)
    {
        ArgumentNullException.ThrowIfNull(onRevoked);
        var subscription = new Subscription(onRevoked, this);
        lock (_lock)
        {
            _subscriptions = _subscriptions.Add(subscription);
        }

        return subscription;
    }

    public void Publish(SessionsRevoked revoked)
    {
        ArgumentNullException.ThrowIfNull(revoked);
        ImmutableArray<Subscription> subscriptions;
        lock (_lock)
        {
            subscriptions = _subscriptions;
        }

        foreach (var subscription in subscriptions)
        {
            try
            {
                subscription.OnRevoked(revoked);
            }
#pragma warning disable CA1031 // A circuit's failure must never reach the sign-out, nor stop the other circuits hearing it.
            catch (Exception error)
#pragma warning restore CA1031
            {
                LogHandlerFailed(logger, revoked.UserId, error.GetType().Name);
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

    private sealed class Subscription(Action<SessionsRevoked> onRevoked, SessionEndNotifier notifier) : IDisposable
    {
        public Action<SessionsRevoked> OnRevoked { get; } = onRevoked;

        public void Dispose() => notifier.Remove(this);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A circuit's handler for the end of user {UserId}'s sessions failed with {ErrorType}; that circuit's next operation still finds the session ended in the database.")]
    private static partial void LogHandlerFailed(ILogger logger, int userId, string errorType);
}
