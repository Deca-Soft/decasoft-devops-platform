using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// Whom the commands of <see cref="ChangeRequestDrafts"/> tell, and what they publish once committed. Whom to tell is read
/// inside the command's own transaction, a re-run's too: a read failing after the commit would report a committed command as failed.
/// </summary>
public sealed class RequestDraftNotices(IChangeRequestRepository requests, RequestNotifications notifications, IRequestEventPublisher events)
{
    /// <inheritdoc cref="RequestNotifications.AddApprovalNeededAsync"/>
    public Task<IReadOnlyList<int>> AddApprovalNeededAsync(ChangeRequest request, int auditEntryId, CancellationToken cancellationToken) =>
        notifications.AddApprovalNeededAsync(request, auditEntryId, cancellationToken);

    /// <summary>Tells the requester when someone else, an Admin, cancelled their request.</summary>
    public IReadOnlyList<int> AddCancelled(ChangeRequest request, int actorUserId, int auditEntryId)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.RequesterUserId == actorUserId ? [] : notifications.AddForRequester(request, NotificationType.CancelledByAdmin, auditEntryId);
    }

    /// <inheritdoc cref="RequestNotifications.AskedToDecideAsync"/>
    public Task<IReadOnlyList<int>> AskedToDecideAsync(int changeRequestId, CancellationToken cancellationToken) =>
        notifications.AskedToDecideAsync(changeRequestId, cancellationToken);

    /// <param name="endsWait">Whether the step ends the request's wait for a decision, so everyone it asked to decide is told.</param>
    public async Task<IReadOnlyList<int>> WaitEndedAsync(bool endsWait, int changeRequestId, int actorUserId, CancellationToken cancellationToken) =>
        endsWait ? await notifications.WaitEndedAsync(changeRequestId, actorUserId, cancellationToken).ConfigureAwait(false) : [];

    /// <summary>For an add-version re-run that found its version committed: the request's version now and whom a new version tells.</summary>
    public async Task<(int? Version, IReadOnlyList<int> Told)> ReadAddedVersionReplayAsync(int changeRequestId, RequestScope scope, CancellationToken cancellationToken)
    {
        var current = await requests.GetVisibleAsync(changeRequestId, scope, ChangeRequestProjections.RowVersion, cancellationToken).ConfigureAwait(false);
        return (current?.Version, await notifications.AskedToDecideAsync(changeRequestId, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>For a step's re-run that found its audit entry committed; see <see cref="CommandKeys.ReadReplayAsync"/>.</summary>
    public async Task<(int? Version, IReadOnlyList<int> Told)> ReadStepReplayAsync(
        int changeRequestId, RequestScope scope, int auditEntryId, bool endsWait, int actorUserId, CancellationToken cancellationToken) =>
        await CommandKeys.ReadReplayAsync(
            requests, notifications, changeRequestId, scope, auditEntryId, await WaitEndedAsync(endsWait, changeRequestId, actorUserId, cancellationToken).ConfigureAwait(false), cancellationToken)
            .ConfigureAwait(false);

    // Only once the change committed, and never what changed: an open page of the request reads it again for its own user.
    public void Publish(int changeRequestId, int? changedVersion, IReadOnlyCollection<int> told)
    {
        if (changedVersion is { } version)
        {
            events.PublishRequestChanged(changeRequestId, version);
        }

        events.PublishNotificationsChanged(told);
    }
}
