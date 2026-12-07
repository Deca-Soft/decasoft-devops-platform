using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

internal static class CommandKeys
{
    /// <returns>Whether this same command (action, request and person) already ran with <paramref name="key"/>.</returns>
    /// <exception cref="DomainException"><see cref="ChangeRequestErrorCodes.CreationKeyInUse"/> when another command used the key.</exception>
    public static async Task<bool> RanBeforeAsync(IAuditEntryRepository audit, Guid key, string action, int changeRequestId, int actorUserId, CancellationToken cancellationToken) =>
        await EntryOfAsync(audit, key, action, changeRequestId, actorUserId, cancellationToken).ConfigureAwait(false) is not null;

    /// <returns>The audit entry this same command wrote with <paramref name="key"/>; null when the key is unused.</returns>
    /// <exception cref="DomainException"><see cref="ChangeRequestErrorCodes.CreationKeyInUse"/> when another command used the key.</exception>
    public static async Task<int?> EntryOfAsync(IAuditEntryRepository audit, Guid key, string action, int changeRequestId, int actorUserId, CancellationToken cancellationToken)
    {
        var used = await audit.GetByCreationKeyAsync(key, ChangeRequestProjections.KeyUse, cancellationToken).ConfigureAwait(false);
        if (used is null)
        {
            return null;
        }

        return string.Equals(used.Action, action, StringComparison.Ordinal) && used.ChangeRequestId == changeRequestId && used.ActorUserId == actorUserId
            ? used.AuditEntryId
            : throw InUse();
    }

    /// <summary>
    /// For a re-run that found its command committed by an attempt whose answer was lost: that attempt published nothing, so the
    /// request's current version and the people its notifications name are published now. Events carry ids only.
    /// </summary>
    /// <param name="alsoTold">Whom the command tells without notifying them, as its first commit would have.</param>
    public static async Task PublishReplayAsync(
        IChangeRequestRepository requests,
        RequestNotifications notifications,
        IRequestEventPublisher events,
        int changeRequestId,
        RequestScope scope,
        int auditEntryId,
        IReadOnlyCollection<int> alsoTold,
        CancellationToken cancellationToken)
    {
        if (await requests.GetVisibleAsync(changeRequestId, scope, ChangeRequestProjections.RowVersion, cancellationToken).ConfigureAwait(false) is { } current)
        {
            events.PublishRequestChanged(changeRequestId, current.Version);
        }

        events.PublishNotificationsChanged([.. await notifications.NotifiedByAsync(auditEntryId, cancellationToken).ConfigureAwait(false), .. alsoTold]);
    }

    public static DomainException InUse() =>
        new(ChangeRequestErrorCodes.CreationKeyInUse, DomainErrorKind.Conflict, "That creation key was used for another change.");
}
