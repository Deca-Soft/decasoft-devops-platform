using Decasoft.DevOpsPlatform.Domain.Notifications;

namespace Decasoft.DevOpsPlatform.Application.Notifications;

/// <summary>Job-only: no page runs it. Read notifications go <see cref="Notification.KeepAfterRead"/> after reading, unread ones <see cref="Notification.KeepUnread"/> after they were made.</summary>
public sealed class NotificationRetention(INotificationRepository notifications, TimeProvider time)
{
    /// <returns>How many rows the batch deleted; fewer than <paramref name="maxCount"/> when none is left.</returns>
    public Task<int> DeleteBatchAsync(int maxCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        var now = time.GetUtcNow();
        return notifications.DeleteExpiredAsync(now - Notification.KeepAfterRead, now - Notification.KeepUnread, maxCount, cancellationToken);
    }
}
