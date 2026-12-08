using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Domain.Notifications;

namespace Decasoft.DevOpsPlatform.Web.UI.Notifications;

public static class NotificationText
{
    public static string Type(NotificationType type) => type switch
    {
        NotificationType.ApprovalNeeded => "Approval needed",
        NotificationType.Approved => "Approved",
        NotificationType.Rejected => "Rejected",
        NotificationType.SecondApprovalNeeded => "Waiting for a second approval",
        NotificationType.PreviewSucceeded => "Preview succeeded",
        NotificationType.PreviewFailed => "Preview failed",
        NotificationType.CancelledByAdmin => "Cancelled by an Admin",
        NotificationType.PreviewNotFinished => "Preview didn't finish",
        _ => "Request changed",
    };

    public static string State(NotificationState state) => state switch
    {
        NotificationState.Unread => "Unread",
        NotificationState.NoLongerNeedsYou => "No longer needs you",
        _ => "Read",
    };

    /// <summary>The bell's accessible name: the count is announced, not only drawn, and never claimed before a read gave it.</summary>
    /// <param name="badge">The last count read; null until a read succeeds.</param>
    /// <param name="unavailable">The last read failed: an earlier count may no longer hold.</param>
    public static string BellLabel(NotificationBadgeDto? badge, bool unavailable) => (badge, unavailable) switch
    {
        (_, true) => "Notifications, count unavailable",
        (null, _) => "Notifications",
        ({ Unread: 0 }, _) => "Notifications, none unread",
        ({ MoreThanCounted: true }, _) => string.Create(CultureInfo.InvariantCulture, $"More than {Notification.BadgeMaxCount} unread notifications"),
        ({ Unread: 1 }, _) => "1 unread notification",
        _ => string.Create(CultureInfo.InvariantCulture, $"{badge.Unread} unread notifications"),
    };

    /// <returns>Null when nothing is unread or the count is unknown: the badge is not drawn.</returns>
    public static string? Count(NotificationBadgeDto? badge, bool unavailable) => unavailable ? null : badge switch
    {
        null or { Unread: 0 } => null,
        { MoreThanCounted: true } => string.Create(CultureInfo.InvariantCulture, $"{Notification.BadgeMaxCount}+"),
        _ => badge.Unread.ToString(CultureInfo.InvariantCulture),
    };
}
