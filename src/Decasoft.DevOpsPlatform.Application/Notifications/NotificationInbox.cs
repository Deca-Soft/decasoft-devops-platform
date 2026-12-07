using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Notifications;

namespace Decasoft.DevOpsPlatform.Application.Notifications;

/// <param name="UserId">The reader: the bell reads again only for events that name it.</param>
/// <param name="Unread">At most <see cref="Notification.BadgeMaxCount"/>.</param>
/// <param name="MoreThanCounted">More unread than <see cref="Notification.BadgeMaxCount"/>: the badge shows "99+".</param>
public sealed record NotificationBadgeDto(int UserId, int Unread, bool MoreThanCounted);

public enum NotificationState
{
    Unread = 1,
    Read = 2,

    /// <summary>
    /// An approval item whose request no longer waits for the reader's decision, or that a newer approval item of the same request
    /// replaced: it counts as read whatever its row says.
    /// </summary>
    NoLongerNeedsYou = 3,
}

/// <param name="RequestTitle">The blueprint's title and the instance, or the stack's name when the blueprint is unknown.</param>
/// <param name="Reason">A rejection's reason as the approver wrote it: user text, read from the decision's audit entry.</param>
public sealed record NotificationItemDto(
    int NotificationId, NotificationType Type, int ChangeRequestId, string RequestTitle, DateTimeOffset CreatedAtUtc, NotificationState State, string? Reason);

/// <param name="MoreThanListed">The reader has more than <see cref="Notification.ListMaxCount"/>; only the newest are listed.</param>
public sealed record NotificationListDto(int UserId, IReadOnlyList<NotificationItemDto> Items, bool MoreThanListed);

/// <summary>
/// The bell's reads and the reader's own read marks. An item is listed and counted only while the reader sees its request, by
/// the request page's rule, and an approval item only while the reader's roles decide on requests. Marking read is the reader's
/// own state: not audited, and with no <c>Version</c>, as repeating it changes nothing.
/// </summary>
public sealed class NotificationInbox(
    INotificationRepository notifications,
    NotificationItems items,
    IAuthorizer authorizer,
    IVisibleScopeResolver visibility,
    ICurrentUser user,
    IRequestEventPublisher events,
    TimeProvider time)
{
    public async Task<NotificationBadgeDto> GetBadgeAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        var unread = await notifications.CountUnreadVisibleAsync(
            user.UserId, visibility.ResolveRequests(), ShowsApprovalItems(), Notification.BadgeMaxCount + 1, cancellationToken).ConfigureAwait(false);
        return new NotificationBadgeDto(user.UserId, Math.Min(unread, Notification.BadgeMaxCount), unread > Notification.BadgeMaxCount);
    }

    public async Task<NotificationListDto> ListAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        var scope = visibility.ResolveRequests();
        var reader = user.UserId;
        var listed = await notifications.ListLatestVisibleAsync(reader, scope, ShowsApprovalItems(), NotificationItems.Listed, cancellationToken).ConfigureAwait(false);
        var shown = listed.Take(Notification.ListMaxCount).ToList();
        if (shown.Count == 0)
        {
            return new NotificationListDto(reader, [], MoreThanListed: false);
        }

        var described = await items.DescribeAsync(shown, scope, reader, cancellationToken).ConfigureAwait(false);
        return new NotificationListDto(reader, described, listed.Count > Notification.ListMaxCount);
    }

    /// <summary>Opening an item marks it read; one already read, or another person's, is left as it is.</summary>
    public async Task MarkReadAsync(int notificationId, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        if (await notifications.MarkReadAsync(notificationId, user.UserId, time.GetUtcNow(), cancellationToken).ConfigureAwait(false) > 0)
        {
            events.PublishNotificationsChanged([user.UserId]);
        }
    }

    /// <param name="upToNotificationId">The newest item the reader's list showed: anything made after it stays unread.</param>
    public async Task MarkAllReadAsync(int upToNotificationId, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        if (await notifications.MarkAllReadAsync(user.UserId, upToNotificationId, time.GetUtcNow(), cancellationToken).ConfigureAwait(false) > 0)
        {
            events.PublishNotificationsChanged([user.UserId]);
        }
    }

    // The token's roles, as for every read; it only shows or hides the approval items, and deciding still goes through the guard.
    private bool ShowsApprovalItems() => SignInRoles.Decides(user.Roles);
}
