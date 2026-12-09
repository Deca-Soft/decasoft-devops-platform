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
    RequestRunRecorder recorder,
    RequestRetries retries)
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
        await recorder.MarkRunAsync(command, MarkerOf(roles), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Queues a new verification of the latest run (DOP-191), for the people who may mark the request as run.</summary>
    /// <exception cref="DomainException">
    /// As <see cref="MarkRunAsync"/>, except that the request must be in Run or Failed; nothing is queued while a verification
    /// of the request waits or runs.
    /// </exception>
    /// <returns>Whether a check was queued: false when one was already waiting or running.</returns>
    public async Task<bool> VerifyAgainAsync(ChangeRequestStepCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.MarkRequestRun, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        return await recorder.VerifyAgainAsync(command, MarkerOf(roles), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Retry after a failed run (docs/18 #12): the same version approved again, with no new decision and a new attempt that waits
    /// to be marked as run. For the people who may mark the request as run.
    /// </summary>
    /// <exception cref="DomainException">
    /// As <see cref="MarkRunAsync"/>, except that the request must be failed; <see cref="ChangeRequestErrorCodes.StackHasOpenRequest"/>
    /// when another request holds the stack; <see cref="ChangeRequestErrorCodes.NewerRunOnStack"/> when another request was marked
    /// as run on the stack after this one; <see cref="ChangeRequestErrorCodes.ScriptsChanged"/>;
    /// <see cref="ChangeRequestErrorCodes.DeploymentMismatch"/> when the environment moved; <see cref="ChangeRequestErrorCodes.TooManyRuns"/>.
    /// </exception>
    public async Task RetryAsync(ChangeRequestStepCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.MarkRequestRun, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        await retries.RetryAsync(command, MarkerOf(roles), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The approved requests the reader may mark as run, oldest first: their own, and every one their scope sees when their roles
    /// read any request's previews. Empty for roles that mark no request as run.
    /// </summary>
    public Task<ChangeRequestListDto> ListReadyToMarkAsync(CancellationToken cancellationToken) => ListMarkableAsync(ChangeRequestStatus.Approved, cancellationToken);

    /// <summary>The failed requests the reader may retry, oldest first, chosen as <see cref="ListReadyToMarkAsync"/> chooses.</summary>
    public async Task<FailedRequestListDto> ListToRecoverAsync(CancellationToken cancellationToken)
    {
        var listed = await ListMarkableAsync(ChangeRequestStatus.Failed, cancellationToken).ConfigureAwait(false);
        return new FailedRequestListDto(listed.Requests, listed.MoreThanListed);
    }

    /// <summary>The Execution page's groups (DOP-193), in the order the page shows them.</summary>
    public static IReadOnlyList<ChangeRequestStatus> ExecutionStatuses { get; } =
        [ChangeRequestStatus.Approved, ChangeRequestStatus.Failed, ChangeRequestStatus.Run, ChangeRequestStatus.Verified];

    /// <summary>
    /// The requests the reader's request scope sees in each of <see cref="ExecutionStatuses"/>, the latest changed first, for every
    /// role that reads requests. Each group is its own capped read, so a long Verified group never pushes Ready to run out.
    /// </summary>
    public async Task<ExecutionListDto> ListExecutionAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        var scope = visibility.ResolveRequests();
        var groups = new List<ExecutionGroupDto>(ExecutionStatuses.Count);
        foreach (var status in ExecutionStatuses)
        {
            var listed = await requests.ListInStatusByLastChangeAsync(status, scope, ChangeRequestProjections.ExecutionItem, cancellationToken).ConfigureAwait(false);
            groups.Add(new ExecutionGroupDto(status, [.. listed.Take(ChangeRequest.ListMaxCount)], listed.Count > ChangeRequest.ListMaxCount));
        }

        return new ExecutionListDto(groups);
    }

    /// <summary>Whether a request's page offers Mark as run to the reader, by the token's roles; the command checks again.</summary>
    public static bool MayMark(IAuthorizer authorizer, bool isMine)
    {
        ArgumentNullException.ThrowIfNull(authorizer);
        return authorizer.IsAllowed(AppAction.MarkRequestRun) && (isMine || authorizer.IsAllowed(AppAction.ReadAnyRequestPreview));
    }

    private async Task<ChangeRequestListDto> ListMarkableAsync(ChangeRequestStatus status, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        if (!authorizer.IsAllowed(AppAction.MarkRequestRun))
        {
            return new ChangeRequestListDto(user.UserId, [], MoreThanListed: false);
        }

        int? requester = authorizer.IsAllowed(AppAction.ReadAnyRequestPreview) ? null : user.UserId;
        var listed = await requests.ListInStatusAsync(status, requester, visibility.ResolveRequests(), ChangeRequestProjections.Summary, cancellationToken).ConfigureAwait(false);
        return new ChangeRequestListDto(user.UserId, [.. listed.Take(ChangeRequest.ListMaxCount)], listed.Count > ChangeRequest.ListMaxCount);
    }

    private RunMarker MarkerOf(IReadOnlyCollection<string> roles) =>
        new(user.UserId, visibility.ResolveRequests(roles), roles.Any(AuthorizationTable.Rows[AppAction.ReadAnyRequestPreview].Contains));
}
