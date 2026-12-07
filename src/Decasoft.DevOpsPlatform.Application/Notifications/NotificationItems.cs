using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Notifications;

/// <summary>
/// Turns the notifications a reader's list shows into the bell's items: each with its request's title, its state for the reader,
/// and a rejection's reason.
/// </summary>
public sealed class NotificationItems(IChangeRequestRepository requests, IAuditEntryRepository audit)
{
    // Property access and constructors only: the repositories translate these to SQL.
    internal static readonly Expression<Func<Notification, ListedNotification>> Listed = n =>
        new ListedNotification(n.Id, n.Type, n.ChangeRequestId, n.SourceKind, n.SourceId, n.CreatedAtUtc, n.ReadAtUtc);

    private static readonly Expression<Func<ChangeRequest, RequestRow>> RequestRows = r =>
        new RequestRow(r.Id, r.StackName, r.Status, r.RequesterUserId, r.FirstApproverUserId);

    private static readonly Expression<Func<AuditEntry, ReasonRow>> ReasonRows = a => new ReasonRow(a.Id, a.Action, a.ChangeJson);

    internal async Task<IReadOnlyList<NotificationItemDto>> DescribeAsync(IReadOnlyList<ListedNotification> shown, RequestScope scope, int reader, CancellationToken cancellationToken)
    {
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
        return [.. shown
            .Where(n => shownRequests.ContainsKey(n.ChangeRequestId))
            .Select(n => ToDto(n, shownRequests[n.ChangeRequestId], reader, newestAsks, reasons))];
    }

    /// <summary>Whether the request still waits for <paramref name="userId"/>'s decision, as the approver's inbox lists it.</summary>
    private static bool AwaitsDecisionOf(ChangeRequestStatus status, int requesterUserId, int? firstApproverUserId, int userId) =>
        status == ChangeRequestStatus.Submitted && requesterUserId != userId && firstApproverUserId != userId;

    private static NotificationItemDto ToDto(ListedNotification row, RequestRow request, int reader, HashSet<int> newestAsks, Dictionary<int, string?> reasons)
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

    private sealed record RequestRow(int ChangeRequestId, string StackName, ChangeRequestStatus Status, int RequesterUserId, int? FirstApproverUserId);

    private sealed record ReasonRow(int AuditEntryId, string Action, string? ChangeJson);
}

internal sealed record ListedNotification(
    int NotificationId, NotificationType Type, int ChangeRequestId, NotificationSource SourceKind, int SourceId, DateTimeOffset CreatedAtUtc, DateTimeOffset? ReadAtUtc);
