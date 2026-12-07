using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Requests;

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
    IChangeRequestRepository requests,
    IAuditEntryRepository audit,
    IAuthorizer authorizer,
    IVisibleScopeResolver visibility,
    ICurrentUser user,
    IRequestEventPublisher events,
    TimeProvider time)
{
    // Property access and constructors only: the repositories translate these to SQL.
    private static readonly Expression<Func<Notification, ListedRow>> ListedRows = n =>
        new ListedRow(n.Id, n.Type, n.ChangeRequestId, n.SourceKind, n.SourceId, n.CreatedAtUtc, n.ReadAtUtc);

    private static readonly Expression<Func<ChangeRequest, RequestRow>> RequestRows = r =>
        new RequestRow(r.Id, r.StackName, r.Status, r.RequesterUserId, r.FirstApproverUserId);

    private static readonly Expression<Func<AuditEntry, ReasonRow>> ReasonRows = a => new ReasonRow(a.Id, a.Action, a.ChangeJson);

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
        var listed = await notifications.ListLatestVisibleAsync(reader, scope, ShowsApprovalItems(), ListedRows, cancellationToken).ConfigureAwait(false);
        var shown = listed.Take(Notification.ListMaxCount).ToList();
        if (shown.Count == 0)
        {
            return new NotificationListDto(reader, [], MoreThanListed: false);
        }

        var requestIds = shown.Select(n => n.ChangeRequestId).Distinct().ToList();
        var shownRequests = (await requests.ListVisibleAmongAsync(requestIds, scope, RequestRows, cancellationToken).ConfigureAwait(false))
            .ToDictionary(r => r.ChangeRequestId);
        var rejectionIds = shown.Where(n => n is { Type: NotificationType.Rejected, SourceKind: NotificationSource.AuditEntry }).Select(n => n.SourceId).ToList();
        var reasons = rejectionIds.Count == 0
            ? []
            : (await audit.ListRequestEntriesAmongAsync(rejectionIds, ReasonRows, cancellationToken).ConfigureAwait(false))
                .Where(entry => string.Equals(entry.Action, AuditEntry.ChangeRequestRejected, StringComparison.Ordinal))
                .ToDictionary(entry => entry.AuditEntryId, entry => RejectionReason.FromJson(entry.ChangeJson));

        // Newest first, so a request's newest approval item is listed whenever an older one is; only that one can still need the reader.
        var newestAsks = shown.Where(n => n.Type == NotificationType.ApprovalNeeded).GroupBy(n => n.ChangeRequestId).Select(asks => asks.Max(n => n.NotificationId)).ToHashSet();

        // A request hidden between the two reads drops its items rather than showing them without a title.
        IReadOnlyList<NotificationItemDto> items = [.. shown
            .Where(n => shownRequests.ContainsKey(n.ChangeRequestId))
            .Select(n => ToDto(n, shownRequests[n.ChangeRequestId], reader, newestAsks, reasons))];
        return new NotificationListDto(reader, items, listed.Count > Notification.ListMaxCount);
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

    /// <summary>Whether the request still waits for <paramref name="userId"/>'s decision, as the approver's inbox lists it.</summary>
    public static bool AwaitsDecisionOf(ChangeRequestStatus status, int requesterUserId, int? firstApproverUserId, int userId) =>
        status == ChangeRequestStatus.Submitted && requesterUserId != userId && firstApproverUserId != userId;

    // The token's roles, as for every read; it only shows or hides the approval items, and deciding still goes through the guard.
    private bool ShowsApprovalItems() => SignInRoles.Decides(user.Roles);

    private static NotificationItemDto ToDto(ListedRow row, RequestRow request, int reader, HashSet<int> newestAsks, Dictionary<int, string?> reasons)
    {
        var state = row.Type == NotificationType.ApprovalNeeded
            && (!newestAsks.Contains(row.NotificationId) || !AwaitsDecisionOf(request.Status, request.RequesterUserId, request.FirstApproverUserId, reader))
            ? NotificationState.NoLongerNeedsYou
            : row.ReadAtUtc is null ? NotificationState.Unread : NotificationState.Read;
        var reason = row is { Type: NotificationType.Rejected, SourceKind: NotificationSource.AuditEntry } ? reasons.GetValueOrDefault(row.SourceId) : null;
        return new NotificationItemDto(row.NotificationId, row.Type, row.ChangeRequestId, Title(request.StackName), row.CreatedAtUtc, state, reason);
    }

    private static string Title(string stackName)
    {
        var (_, blueprintKey, instance) = RequestStacks.Parts(stackName);
        var blueprint = BlueprintRegistry.All.FirstOrDefault(b => string.Equals(b.Key, blueprintKey, StringComparison.Ordinal));
        return blueprint is null || instance.Length == 0 ? stackName : $"{blueprint.Title} {instance}";
    }

    private sealed record ListedRow(
        int NotificationId, NotificationType Type, int ChangeRequestId, NotificationSource SourceKind, int SourceId, DateTimeOffset CreatedAtUtc, DateTimeOffset? ReadAtUtc);

    private sealed record RequestRow(int ChangeRequestId, string StackName, ChangeRequestStatus Status, int RequesterUserId, int? FirstApproverUserId);

    private sealed record ReasonRow(int AuditEntryId, string Action, string? ChangeJson);
}
