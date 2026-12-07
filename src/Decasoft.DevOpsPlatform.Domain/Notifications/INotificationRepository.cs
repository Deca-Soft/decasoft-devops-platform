using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Domain.Notifications;

public interface INotificationRepository
{
    void Add(Notification notification);

    /// <summary>
    /// The recipient's newest notifications whose request <paramref name="scope"/> sees, newest first; at most one more than
    /// <see cref="Notification.ListMaxCount"/>. Approval items only when <paramref name="withApprovalItems"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListLatestVisibleAsync<TResult>(
        int recipientUserId, RequestScope scope, bool withApprovalItems, Expression<Func<Notification, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The recipient's unread notifications whose request <paramref name="scope"/> sees, counted up to <paramref name="upTo"/>. An
    /// approval item counts only while its request still waits for the recipient's decision, and only the recipient's newest
    /// approval item of that request.
    /// </summary>
    Task<int> CountUnreadVisibleAsync(int recipientUserId, RequestScope scope, bool withApprovalItems, int upTo, CancellationToken cancellationToken);

    /// <summary>Sets the read time on the recipient's own unread row; a row already read keeps its time.</summary>
    /// <returns>The rows that now hold <paramref name="readAtUtc"/>, so the statement run again after a lost answer reports the rows it marked.</returns>
    Task<int> MarkReadAsync(int notificationId, int recipientUserId, DateTimeOffset readAtUtc, CancellationToken cancellationToken);

    /// <summary>The recipient's unread rows up to <paramref name="upToNotificationId"/>: a row made after the reader's list was read stays unread.</summary>
    /// <returns>As <see cref="MarkReadAsync"/>.</returns>
    Task<int> MarkAllReadAsync(int recipientUserId, int upToNotificationId, DateTimeOffset readAtUtc, CancellationToken cancellationToken);

    /// <summary>Whom the notifications of one source name, by id; at most <see cref="Notification.MaxRecipientsPerSource"/>.</summary>
    Task<IReadOnlyList<int>> ListRecipientsOfSourceAsync(NotificationSource sourceKind, int sourceId, CancellationToken cancellationToken);

    /// <summary>Whom the request's notifications of <paramref name="type"/> name, by id; at most <see cref="Notification.MaxRecipientsPerSource"/>.</summary>
    Task<IReadOnlyList<int>> ListRecipientsOfRequestAsync(int changeRequestId, NotificationType type, CancellationToken cancellationToken);

    /// <summary>At most <paramref name="maxCount"/> rows read before <paramref name="readBeforeUtc"/> or left unread since before <paramref name="createdBeforeUtc"/>.</summary>
    Task<int> DeleteExpiredAsync(DateTimeOffset readBeforeUtc, DateTimeOffset createdBeforeUtc, int maxCount, CancellationToken cancellationToken);
}
