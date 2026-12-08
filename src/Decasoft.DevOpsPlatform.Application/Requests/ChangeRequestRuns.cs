using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// Mark as run (docs/01 "Modos de ejecución"): a person records that they ran an approved version's scripts by hand. The same
/// people who may download those scripts may: the requester, or a person whose roles read any request's previews and whose
/// request scope sees the request.
/// </summary>
public sealed class ChangeRequestRuns(
    IChangeRequestRepository requests,
    IAuthorizer authorizer,
    IActionGuard guard,
    IVisibleScopeResolver visibility,
    ICurrentUser user,
    RequestRunRecorder recorder)
{
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NotFound"/> for a missing request and a hidden one alike; Forbidden unless the user
    /// made the request or may read every request's previews; <see cref="ChangeRequestErrorCodes.NotAllowedInStatus"/> unless it
    /// is approved; <see cref="ChangeRequestErrorCodes.VersionConflict"/>; <see cref="ChangeRequestErrorCodes.ApprovalsMissing"/>
    /// when the approved version has fewer approvals than its environment needs now; <see cref="ChangeRequestErrorCodes.CreationKeyInUse"/>
    /// for a key another command used.
    /// </exception>
    public async Task MarkRunAsync(ChangeRequestStepCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.MarkRequestRun, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var marker = new RunMarker(user.UserId, visibility.ResolveRequests(roles), roles.Any(AuthorizationTable.Rows[AppAction.ReadAnyRequestPreview].Contains));
        await recorder.MarkRunAsync(command, marker, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The approved requests the reader may mark as run, oldest first: their own, and every one their scope sees when their roles
    /// read any request's previews. Empty for roles that mark no request as run.
    /// </summary>
    public async Task<ChangeRequestListDto> ListReadyToMarkAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        if (!authorizer.IsAllowed(AppAction.MarkRequestRun))
        {
            return new ChangeRequestListDto(user.UserId, [], MoreThanListed: false);
        }

        int? requester = authorizer.IsAllowed(AppAction.ReadAnyRequestPreview) ? null : user.UserId;
        var listed = await requests.ListApprovedAsync(requester, visibility.ResolveRequests(), ChangeRequestProjections.Summary, cancellationToken).ConfigureAwait(false);
        return new ChangeRequestListDto(user.UserId, [.. listed.Take(ChangeRequest.ListMaxCount)], listed.Count > ChangeRequest.ListMaxCount);
    }

    /// <summary>Whether a request's page offers Mark as run to the reader, by the token's roles; the command checks again.</summary>
    public static bool MayMark(IAuthorizer authorizer, bool isMine)
    {
        ArgumentNullException.ThrowIfNull(authorizer);
        return authorizer.IsAllowed(AppAction.MarkRequestRun) && (isMine || authorizer.IsAllowed(AppAction.ReadAnyRequestPreview));
    }
}
