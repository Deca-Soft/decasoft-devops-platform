using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Notifications;

/// <summary>
/// Adds the notifications a request command or a preview's end makes, inside that command's own transaction, so they commit
/// or roll back with its audit entry or result. Not audited itself: the command that makes them is. Each method returns whom it
/// notified, for the caller to publish once the transaction committed.
/// </summary>
public sealed class RequestNotifications(INotificationRepository notifications, IUserRepository users, TimeProvider time)
{
    /// <summary>
    /// To everyone whose latest sign-in carried a role that decides on requests, except the requester and, for a production
    /// change's second approval, its first approver.
    /// </summary>
    /// <param name="auditEntryId">The saved entry of the submission or of the first approval.</param>
    public async Task<IReadOnlyList<int>> AddApprovalNeededAsync(ChangeRequest request, int auditEntryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var approvers = await users.ListIdsSignedInWithAnyAsync(SignInRoles.Deciding, Notification.MaxApproversNotified, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<int> recipients = [.. approvers.Where(userId => userId != request.RequesterUserId && userId != request.FirstApproverUserId)];
        var now = time.GetUtcNow();
        foreach (var recipient in recipients)
        {
            notifications.Add(Notification.Create(recipient, NotificationType.ApprovalNeeded, request.Id, NotificationSource.AuditEntry, auditEntryId, now));
        }

        return recipients;
    }

    /// <param name="auditEntryId">The saved entry of the command the requester is told about.</param>
    public IReadOnlyList<int> AddForRequester(ChangeRequest request, NotificationType type, int auditEntryId)
    {
        ArgumentNullException.ThrowIfNull(request);
        notifications.Add(Notification.Create(request.RequesterUserId, type, request.Id, NotificationSource.AuditEntry, auditEntryId, time.GetUtcNow()));
        return [request.RequesterUserId];
    }

    /// <summary>Whom a committed command's notifications name, for a re-run that found the command done to publish again.</summary>
    public Task<IReadOnlyList<int>> NotifiedByAsync(int auditEntryId, CancellationToken cancellationToken) =>
        notifications.ListRecipientsOfSourceAsync(NotificationSource.AuditEntry, auditEntryId, cancellationToken);

    /// <summary>To whoever queued the run, which only the requester does.</summary>
    /// <param name="run">A saved run that has just succeeded or failed.</param>
    public IReadOnlyList<int> AddPreviewFinished(PreviewRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var type = run.Status switch
        {
            PreviewRunStatus.Succeeded => NotificationType.PreviewSucceeded,
            PreviewRunStatus.Failed => NotificationType.PreviewFailed,
            _ => throw new InvalidOperationException("Only a finished preview is notified."),
        };
        notifications.Add(Notification.Create(run.RequestedByUserId, type, run.ChangeRequestId, NotificationSource.PreviewRun, run.Id, time.GetUtcNow()));
        return [run.RequestedByUserId];
    }
}
