using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Notifications;

internal sealed class NotificationRepository(PlatformDbContext db) : INotificationRepository
{
    public void Add(Notification notification) => db.Set<Notification>().Add(notification);

    public async Task<IReadOnlyList<TResult>> ListLatestVisibleAsync<TResult>(
        int recipientUserId, RequestScope scope, bool withApprovalItems, Expression<Func<Notification, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        var visible = RequestVisibility.Of(db, scope);
        return await db.Set<Notification>()
            .Where(n => n.RecipientUserId == recipientUserId
                && (withApprovalItems || n.Type != NotificationType.ApprovalNeeded)
                && visible.Any(r => r.Id == n.ChangeRequestId))
            .OrderByDescending(n => n.Id)
            .Take(Notification.ListMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<int> CountUnreadVisibleAsync(int recipientUserId, RequestScope scope, bool withApprovalItems, int upTo, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(upTo);
        var visible = RequestVisibility.Of(db, scope);
        var notifications = db.Set<Notification>();

        // An approval item counts while its request waits for this reader's decision, as the approver's inbox lists it, and only
        // the newest: a resubmission or a first production approval asks the same person again about the same request.
        return notifications
            .Where(n => n.RecipientUserId == recipientUserId
                && n.ReadAtUtc == null
                && visible.Any(r => r.Id == n.ChangeRequestId
                    && (n.Type != NotificationType.ApprovalNeeded
                        || (withApprovalItems
                            && r.Status == ChangeRequestStatus.Submitted
                            && r.RequesterUserId != recipientUserId
                            && (r.FirstApproverUserId == null || r.FirstApproverUserId != recipientUserId))))
                && (n.Type != NotificationType.ApprovalNeeded
                    || !notifications.Any(newer => newer.RecipientUserId == recipientUserId
                        && newer.Id > n.Id
                        && newer.ChangeRequestId == n.ChangeRequestId
                        && newer.Type == NotificationType.ApprovalNeeded)))
            .OrderByDescending(n => n.Id)
            .Take(upTo)
            .CountAsync(cancellationToken);
    }

    public Task<int> MarkReadAsync(int notificationId, int recipientUserId, DateTimeOffset readAtUtc, CancellationToken cancellationToken)
    {
        var readAt = readAtUtc.ToUniversalTime();
        return db.Set<Notification>()
            .Where(n => n.Id == notificationId && n.RecipientUserId == recipientUserId && (n.ReadAtUtc == null || n.ReadAtUtc == readAt))
            .ExecuteUpdateAsync(set => set.SetProperty(n => n.ReadAtUtc, readAt), cancellationToken);
    }

    public Task<int> MarkAllReadAsync(int recipientUserId, int upToNotificationId, DateTimeOffset readAtUtc, CancellationToken cancellationToken)
    {
        var readAt = readAtUtc.ToUniversalTime();
        return db.Set<Notification>()
            .Where(n => n.RecipientUserId == recipientUserId && n.Id <= upToNotificationId && (n.ReadAtUtc == null || n.ReadAtUtc == readAt))
            .ExecuteUpdateAsync(set => set.SetProperty(n => n.ReadAtUtc, readAt), cancellationToken);
    }

    public async Task<IReadOnlyList<int>> ListRecipientsOfSourceAsync(NotificationSource sourceKind, int sourceId, CancellationToken cancellationToken) =>
        await db.Set<Notification>()
            .AsNoTracking()
            .Where(n => n.SourceKind == sourceKind && n.SourceId == sourceId)
            .Select(n => n.RecipientUserId)
            .Distinct()
            .OrderBy(recipientUserId => recipientUserId)
            .Take(Notification.MaxRecipientsPerSource)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<IReadOnlyList<int>> ListRecipientsOfRequestAsync(int changeRequestId, NotificationType type, CancellationToken cancellationToken) =>
        await db.Set<Notification>()
            .AsNoTracking()
            .Where(n => n.ChangeRequestId == changeRequestId && n.Type == type)
            .Select(n => n.RecipientUserId)
            .Distinct()
            .OrderBy(recipientUserId => recipientUserId)
            .Take(Notification.MaxRecipientsPerSource)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<int> DeleteExpiredAsync(DateTimeOffset readBeforeUtc, DateTimeOffset createdBeforeUtc, int maxCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        var expired = db.Set<Notification>()
            .Where(n => (n.ReadAtUtc != null && n.ReadAtUtc < readBeforeUtc) || (n.ReadAtUtc == null && n.CreatedAtUtc < createdBeforeUtc));

        // Bounded by the batch's highest id: a retried delete re-checks the same rows instead of taking the next batch.
        var upTo = await expired.OrderBy(n => n.Id).Take(maxCount).Select(n => (int?)n.Id).MaxAsync(cancellationToken).ConfigureAwait(false);
        return upTo is { } lastId
            ? await expired.Where(n => n.Id <= lastId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false)
            : 0;
    }
}
