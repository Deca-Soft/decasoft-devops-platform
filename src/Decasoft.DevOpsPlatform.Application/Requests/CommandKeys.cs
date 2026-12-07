using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

internal static class CommandKeys
{
    /// <returns>Whether this same command (action, request and person) already ran with <paramref name="key"/>.</returns>
    /// <exception cref="DomainException"><see cref="ChangeRequestErrorCodes.CreationKeyInUse"/> when another command used the key.</exception>
    public static async Task<bool> RanBeforeAsync(IAuditEntryRepository audit, Guid key, string action, int changeRequestId, int actorUserId, CancellationToken cancellationToken)
    {
        var used = await audit.GetByCreationKeyAsync(key, ChangeRequestProjections.KeyUse, cancellationToken).ConfigureAwait(false);
        if (used is null)
        {
            return false;
        }

        return string.Equals(used.Action, action, StringComparison.Ordinal) && used.ChangeRequestId == changeRequestId && used.ActorUserId == actorUserId
            ? true
            : throw InUse();
    }

    public static DomainException InUse() =>
        new(ChangeRequestErrorCodes.CreationKeyInUse, DomainErrorKind.Conflict, "That creation key was used for another change.");
}
