using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <param name="CreationKey">Created by the page once per click: a repeated decision is recorded once.</param>
/// <param name="BundleHash">The bundle hash the approver was shown.</param>
/// <param name="Reason">Why the request is rejected, for the requester; required to reject, ignored by an approval.</param>
public sealed record DecideRequestCommand(Guid CreationKey, int ChangeRequestId, int ExpectedVersion, string BundleHash, string? Reason = null);

/// <summary>Production takes two approvals from two approvers (docs/08-review X2).</summary>
public sealed class ChangeRequestApprovals(
    IChangeRequestRepository requests,
    IProjectEnvironmentRepository environments,
    IPreviewRunRepository previews,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    TemplateGate gate,
    ISecretScanner secrets,
    IAuthorizer authorizer,
    IActionGuard guard,
    IVisibleScopeResolver visibility,
    ICurrentUser user,
    RequestNotifications notifications,
    IRequestEventPublisher events,
    TimeProvider time)
{
    public const int ReasonMaxLength = 500;

    /// <summary>
    /// Approves the latest version. When its environment is production, the first approval leaves the request submitted and a
    /// second approver's approves it.
    /// </summary>
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NotFound"/>; <see cref="ChangeRequestErrorCodes.ApproverIsRequester"/> and
    /// <see cref="ChangeRequestErrorCodes.ApproverAlreadyDecided"/> (Forbidden); <see cref="ChangeRequestErrorCodes.VersionConflict"/>
    /// and <see cref="ChangeRequestErrorCodes.BundleChanged"/> (Conflict) when the request changed after it was read;
    /// <see cref="ChangeRequestErrorCodes.PreviewRequired"/>; <see cref="ChangeRequestErrorCodes.ScriptsChanged"/> (Conflict)
    /// when the bundle rebuilt with today's script generator no longer has the approved hash; a refusal of
    /// <see cref="DeploymentScriptGenerator.DemandDeployable"/>; <see cref="ChangeRequestErrorCodes.CreationKeyInUse"/> for a key
    /// another command used.
    /// </exception>
    public async Task ApproveAsync(DecideRequestCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.ApproveRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        await DecideAsync(
            command,
            AuditEntry.ChangeRequestApproved,
            visibility.ResolveRequests(roles),
            async (request, isProduction, ct) =>
            {
                var decision = request.Approve(command.ExpectedVersion, command.CreationKey, user.UserId, command.BundleHash, isProduction, time.GetUtcNow());
                await RequireSameBundleTodayAsync(request, command.BundleHash, ct).ConfigureAwait(false);
                return AuditEntry.RequestApproved(command.CreationKey, decision, time.GetUtcNow());
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The reason is kept in the decision's audit entry, so the requester reads it in the request's history.</summary>
    /// <exception cref="DomainException">
    /// As <see cref="ApproveAsync"/>, without the preview and script checks; <see cref="ChangeRequestErrorCodes.ReasonRequired"/>,
    /// <see cref="ChangeRequestErrorCodes.ReasonTooLong"/>, <see cref="ChangeRequestErrorCodes.ReasonHoldsSecret"/>, or
    /// <see cref="ChangeRequestErrorCodes.ReasonScanTooLong"/> or <see cref="ChangeRequestErrorCodes.ReasonScanOutOfTime"/> when the
    /// secret scan of the reason could not finish.
    /// </exception>
    public async Task RejectAsync(DecideRequestCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.ApproveRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var reasonJson = ReasonJson(command.Reason);
        await DecideAsync(
            command,
            AuditEntry.ChangeRequestRejected,
            visibility.ResolveRequests(roles),
            (request, isProduction, _) =>
            {
                var decision = request.Reject(command.ExpectedVersion, command.CreationKey, user.UserId, command.BundleHash, isProduction, time.GetUtcNow());
                return Task.FromResult(AuditEntry.RequestRejected(command.CreationKey, decision, reasonJson, time.GetUtcNow()));
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The submitted requests the approver may still decide on: not their own, and not one whose latest version they already
    /// approved. Oldest first.
    /// </summary>
    /// <exception cref="DomainException">Forbidden for a user who may not decide on requests.</exception>
    public async Task<ChangeRequestListDto> ListAwaitingDecisionAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        if (!authorizer.IsAllowed(AppAction.ApproveRequest))
        {
            throw RoleAuthorizer.Forbidden();
        }

        var listed = await requests.ListAwaitingDecisionAsync(user.UserId, visibility.ResolveRequests(), ChangeRequestProjections.Summary, cancellationToken).ConfigureAwait(false);
        return new ChangeRequestListDto(user.UserId, [.. listed.Take(ChangeRequest.ListMaxCount)], listed.Count > ChangeRequest.ListMaxCount);
    }

    /// <summary>Whether the user's roles decide on requests: a request's page offers Approve and Reject only then.</summary>
    public Task<bool> GetDecisionAccessAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(authorizer.IsAllowed(AppAction.ApproveRequest));
    }

    private async Task DecideAsync(
        DecideRequestCommand command, string action, RequestScope scope, Func<ChangeRequest, bool, CancellationToken, Task<AuditEntry>> decide, CancellationToken cancellationToken)
    {
        var actor = user.UserId;
        var attempts = 0;
        ChangedRequest? changed = null;
        IReadOnlyList<int> notified = [];
        try
        {
            await unitOfWork.ExecuteInTransactionAsync(
                async ct =>
                {
                    attempts++;
                    changed = null;
                    notified = [];
                    if (await CommandKeys.EntryOfAsync(audit, command.CreationKey, action, command.ChangeRequestId, actor, ct).ConfigureAwait(false) is { } entryId)
                    {
                        // Only a re-run within this call publishes again. A separate repeat publishes nothing: its first call did, unless
                        // that call's retries gave up after the commit, and then open pages and bells catch up only on their next read.
                        if (attempts > 1)
                        {
                            var waitEnded = await notifications.WaitEndedAsync(command.ChangeRequestId, actor, ct).ConfigureAwait(false);
                            (changed, notified) = await CommandKeys.ReadReplayAsync(requests, notifications, command.ChangeRequestId, scope, entryId, waitEnded, ct).ConfigureAwait(false);
                        }

                        return;
                    }

                    if (await requests.GetVisibleAsync(command.ChangeRequestId, scope, ChangeRequestProjections.Facts, ct).ConfigureAwait(false) is null)
                    {
                        throw ChangeRequest.NotFoundError();
                    }

                    // The environment's production flag can't change while this request is open (ProjectEnvironment.Change), so the
                    // rule read here is still the environment's when the decision commits.
                    var request = await requests.GetForUpdateAsync(command.ChangeRequestId, ct).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
                    var environment = await environments.GetForUpdateAsync(request.EnvironmentId, ct).ConfigureAwait(false) ?? throw ChangeRequest.EnvironmentNotFoundError();
                    var entry = await decide(request, environment.IsProduction, ct).ConfigureAwait(false);
                    audit.Add(entry);
                    // The notifications name the entry's id, which its insert gives.
                    await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                    notified = [.. await NotifyAsync(request, entry.Id, ct).ConfigureAwait(false),
                        .. await notifications.WaitEndedAsync(command.ChangeRequestId, actor, ct).ConfigureAwait(false)];
                    changed = new ChangedRequest(request.Version, request.RequesterUserId);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code is PersistenceErrorCodes.DuplicateKey or PersistenceErrorCodes.ConcurrencyConflict)
        {
            // Only a decision with this command's key is done: one taken by another approver meanwhile is a conflict.
            if (!await CommandKeys.RanBeforeAsync(audit, command.CreationKey, action, command.ChangeRequestId, actor, cancellationToken).ConfigureAwait(false))
            {
                throw;
            }

            notified = [];
        }

        if (changed is not null)
        {
            events.PublishRequestChanged(command.ChangeRequestId, changed.Version, changed.RequesterUserId);
        }

        events.PublishNotificationsChanged(notified);
    }

    // A first production approval leaves the request submitted for a second approver; any other decision ends the wait.
    private async Task<IReadOnlyList<int>> NotifyAsync(ChangeRequest request, int auditEntryId, CancellationToken cancellationToken) =>
        request switch
        {
            { Status: ChangeRequestStatus.Submitted, FirstApproverUserId: not null } =>
                [.. notifications.AddForRequester(request, NotificationType.SecondApprovalNeeded, auditEntryId),
                    .. await notifications.AddApprovalNeededAsync(request, auditEntryId, cancellationToken).ConfigureAwait(false)],
            { Status: ChangeRequestStatus.Approved } => notifications.AddForRequester(request, NotificationType.Approved, auditEntryId),
            { Status: ChangeRequestStatus.Rejected } => notifications.AddForRequester(request, NotificationType.Rejected, auditEntryId),
            _ => [],
        };

    // The audit ledger never deletes a row, so a reason that looks like a secret is refused rather than kept for good.
    private string ReasonJson(string? reason)
    {
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DomainException(ChangeRequestErrorCodes.ReasonRequired, DomainErrorKind.Validation, "A rejection needs a reason for the requester.");
        }

        if (trimmed.Length > ReasonMaxLength)
        {
            throw new DomainException(ChangeRequestErrorCodes.ReasonTooLong, DomainErrorKind.Validation, $"A reason is at most {ReasonMaxLength} characters.");
        }

        new SecretScanRefusal(ChangeRequestErrorCodes.ReasonHoldsSecret, ChangeRequestErrorCodes.ReasonScanTooLong, ChangeRequestErrorCodes.ReasonScanOutOfTime)
            .Demand(secrets.Scan(trimmed), "the reason");

        return RejectionReason.ToJson(trimmed);
    }

    // The approval pins DeploymentScriptGenerator.Version: the version's bundle, rebuilt now from what its preview ran, must
    // still hash to what the approver saw, or a stored approval would cover scripts nobody approved.
    private async Task RequireSameBundleTodayAsync(ChangeRequest request, string bundleHash, CancellationToken cancellationToken)
    {
        var preview = await previews.GetLatestForVersionAsync(request.Id, request.VersionCount, RequestPreviewProjections.Deployment, cancellationToken).ConfigureAwait(false);
        if (preview is null
            || PreviewRun.StatusAt(preview.Status, preview.ExpiresAtUtc, time.GetUtcNow()) != PreviewRunStatus.Succeeded
            || !string.Equals(preview.BundleHash, bundleHash, StringComparison.Ordinal))
        {
            throw new DomainException(ChangeRequestErrorCodes.PreviewRequired, DomainErrorKind.Rule, "A version is approved once its latest preview has succeeded (docs/23 §4.4).");
        }

        var (inputs, settings) = PreviewDeployment.Read(preview.Deployment);
        var prepared = PreparedDeployment.Prepare(gate, inputs);
        DeploymentScriptGenerator.DemandDeployable(prepared, settings);
        var today = ApprovalBundle.Create(prepared, settings, DeploymentScriptGenerator.Version).Sha256;
        if (!string.Equals(today, bundleHash, StringComparison.Ordinal))
        {
            throw new DomainException(
                ChangeRequestErrorCodes.ScriptsChanged, DomainErrorKind.Conflict, "The deployment scripts changed since this version was made; it needs a new version and preview.");
        }
    }
}
