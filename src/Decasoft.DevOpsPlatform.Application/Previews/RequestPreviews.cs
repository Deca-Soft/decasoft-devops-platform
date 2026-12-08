using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Previews;

/// <param name="CreationKey">Created by the caller once per command, so a retried command finds the run it already queued.</param>
public sealed record QueuePreviewCommand(int ChangeRequestId, int VersionNumber, Guid CreationKey);

/// <summary>
/// Queues a what-if preview of a request version and reads its latest result. The preview job makes the Azure call later,
/// after the run and its audit entry are committed together. Both see only the requests the caller's request scope sees, as
/// the request services do: what-if names resources of the whole group.
/// </summary>
public sealed class RequestPreviews(
    IPreviewRunRepository runs,
    IChangeRequestRepository requests,
    IProjectEnvironmentRepository environments,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    TemplateGate gate,
    IPreviewQueueTrigger trigger,
    IAuthorizer authorizer,
    IActionGuard guard,
    IVisibleScopeResolver visibility,
    ICurrentUser user,
    RequestNotifications notifications,
    IRequestEventPublisher events,
    TimeProvider time)
{
    /// <param name="inputs">What the version's bundle was built from; the bundle rebuilt from them must hash to the version's bundle hash.</param>
    /// <returns>
    /// The run's id; the same id for a command repeated with the same <see cref="QueuePreviewCommand.CreationKey"/>, and the
    /// version's open run when it has one.
    /// </returns>
    /// <exception cref="DomainException">
    /// A refusal of the gate, the parameters or <see cref="DeploymentScriptGenerator.DemandDeployable"/>;
    /// <see cref="PreviewErrorCodes.RequestNotFound"/> also for a request outside the user's request scope, from the roles Entra
    /// ID verified; <see cref="PreviewErrorCodes.NotAuthor"/> when the current user didn't write the
    /// version; <see cref="PreviewErrorCodes.NotAllowedInStatus"/> for a closed request;
    /// <see cref="PreviewErrorCodes.EnvironmentMismatch"/> when the inputs aren't for the request's environment, its
    /// subscription and group as they are now, or its stack; <see cref="PreviewErrorCodes.BundleMismatch"/> when the inputs
    /// aren't the version's; <see cref="PreviewErrorCodes.TooManyOpen"/>; <see cref="PreviewErrorCodes.CreationKeyInUse"/>.
    /// </exception>
    public async Task<int> QueueAsync(QueuePreviewCommand command, DeploymentInputs inputs, StackSettings settings, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.RequestPreview, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(settings);
        if (inputs.RequestId != command.ChangeRequestId)
        {
            throw new DomainException(PreviewErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "The deployment is for another request.");
        }

        // Everything below checks the copy the job will read back, so what is stored is what was hashed and scanned.
        var deployment = PreviewDeployment.Write(inputs, settings);
        var (stored, storedSettings) = PreviewDeployment.Read(deployment);
        var prepared = PreparedDeployment.Prepare(gate, stored);
        DeploymentScriptGenerator.DemandDeployable(prepared, storedSettings);
        var bundleHash = ApprovalBundle.Create(prepared, storedSettings, DeploymentScriptGenerator.Version).Sha256;
        var scope = visibility.ResolveRequests(roles);
        var actor = user.UserId;

        var previewRunId = 0;
        IReadOnlyList<int> notified = [];
        int? expiredRunId = null;
        int? expiredByEarlierAttempt = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                notified = [];
                expiredByEarlierAttempt = expiredRunId ?? expiredByEarlierAttempt;
                expiredRunId = null;
                // A retry after a commit whose answer was lost finds the run the first attempt wrote.
                if (await runs.GetForUpdateByCreationKeyAsync(command.CreationKey, ct).ConfigureAwait(false) is { } existing)
                {
                    if (existing.ChangeRequestId != command.ChangeRequestId || existing.VersionNumber != command.VersionNumber || existing.RequestedByUserId != actor)
                    {
                        throw new DomainException(PreviewErrorCodes.CreationKeyInUse, DomainErrorKind.Conflict, "That creation key was used for another preview.");
                    }

                    previewRunId = existing.Id;
                    await ReadEarlierExpiryAsync(ct).ConfigureAwait(false);
                    return;
                }

                var target = await GetVisibleTargetAsync(command.ChangeRequestId, command.VersionNumber, scope, ct).ConfigureAwait(false);
                var version = target.Version
                    ?? throw new DomainException(PreviewErrorCodes.VersionNotFound, DomainErrorKind.NotFound, "The change request has no such version.");
                if (version.AuthorUserId != actor)
                {
                    throw new DomainException(PreviewErrorCodes.NotAuthor, DomainErrorKind.Forbidden, "Only the person who wrote a version previews it.");
                }

                if (!ChangeRequest.OpenStatuses.Contains(target.Status))
                {
                    throw new DomainException(PreviewErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, "Only an open change request is previewed.");
                }

                var environment = await environments.GetForUpdateAsync(target.EnvironmentId, ct).ConfigureAwait(false) ?? throw RequestNotFound();
                if (!IsForTarget(stored, prepared, target, environment))
                {
                    throw new DomainException(PreviewErrorCodes.EnvironmentMismatch, DomainErrorKind.Conflict, "The deployment is not for the request's environment and stack as they are now.");
                }

                if (!string.Equals(version.BundleHash, bundleHash, StringComparison.Ordinal))
                {
                    throw new DomainException(PreviewErrorCodes.BundleMismatch, DomainErrorKind.Conflict, "The deployment is not the one the version's bundle was made from.");
                }

                var now = time.GetUtcNow();
                if (await runs.GetOpenForVersionForUpdateAsync(command.ChangeRequestId, command.VersionNumber, ct).ConfigureAwait(false) is { } open)
                {
                    if (now < open.ExpiresAtUtc)
                    {
                        previewRunId = open.Id;
                        await ReadEarlierExpiryAsync(ct).ConfigureAwait(false);
                        return;
                    }

                    // An expired row still holds the version's one open slot in the database's unique index.
                    open.Fail(open.Version, PreviewFailureCodes.TimedOut, azureErrorCode: null, now);
                    expiredRunId = open.Id;
                    notified = notifications.AddPreviewFinished(open);
                    await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                }

                // A burst across different versions can pass this count together: the cap is a fairness limit, not a guarantee.
                if (await runs.CountOpenRequestedByAsync(actor, now, ct).ConfigureAwait(false) >= PreviewRun.MaxOpenPerUser)
                {
                    throw new DomainException(PreviewErrorCodes.TooManyOpen, DomainErrorKind.Rule, $"At most {PreviewRun.MaxOpenPerUser} of a person's previews wait or run at once.");
                }

                var run = PreviewRun.Queue(command.CreationKey, command.ChangeRequestId, command.VersionNumber, bundleHash, actor, deployment, now);
                runs.Add(run);
                try
                {
                    await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                }
                catch (DomainException error) when (error.Code == PreviewErrorCodes.OpenRunExists)
                {
                    // Another queue of this version committed between the read above and this insert; its run is the answer.
                    var winner = await runs.GetLatestForVersionAsync(command.ChangeRequestId, command.VersionNumber, PreviewRunProjections.State, ct).ConfigureAwait(false);
                    if (winner is null)
                    {
                        throw;
                    }

                    previewRunId = winner.PreviewRunId;
                    await ReadEarlierExpiryAsync(ct).ConfigureAwait(false);
                    return;
                }

                audit.Add(AuditEntry.PreviewQueued(command.CreationKey, run, now));
                previewRunId = run.Id;
                await ReadEarlierExpiryAsync(ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        // Every answer wakes the job, an existing run's too: the pass that should take it may have stopped.
        if (notified.Count > 0)
        {
            events.PublishPreviewFinished(command.ChangeRequestId);
            events.PublishNotificationsChanged(notified);
        }

        trigger.RequestRun();
        return previewRunId;

        // An attempt whose commit answer was lost may have finished the expired run and published nothing; its notification
        // exists only if that finish committed. Read at every return of the operation: after the commit, a failing read would
        // report a committed queue as failed.
        async Task ReadEarlierExpiryAsync(CancellationToken ct)
        {
            if (notified.Count == 0 && expiredByEarlierAttempt is { } earlierExpiry)
            {
                notified = await notifications.NotifiedByPreviewAsync(earlierExpiry, ct).ConfigureAwait(false);
            }
        }
    }

    /// <exception cref="DomainException">
    /// NotFound for a missing request and for one outside the user's request scope; Forbidden unless the user requested the
    /// change or may read every request's previews.
    /// </exception>
    public async Task<PreviewRunDto?> GetLatestAsync(int changeRequestId, int versionNumber, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadPreviews);
        var target = await GetVisibleTargetAsync(changeRequestId, versionNumber, visibility.ResolveRequests(), cancellationToken).ConfigureAwait(false);

        // Resource IDs name what a project has; a requester reads only their own requests' previews.
        if (target.RequesterUserId != user.UserId && !authorizer.IsAllowed(AppAction.ReadAnyRequestPreview))
        {
            throw new DomainException(AuthErrorCodes.Forbidden, DomainErrorKind.Forbidden, "Only the requester and the approvers read a request's previews.");
        }

        var row = await runs.GetLatestForVersionAsync(changeRequestId, versionNumber, PreviewRunProjections.Row, cancellationToken).ConfigureAwait(false);
        return row?.ToDto(time.GetUtcNow());
    }

    /// <param name="changeRequestIds">At most <see cref="ChangeRequest.ListMaxCount"/>.</param>
    /// <returns>
    /// By request id, for each of the caller's own requests among <paramref name="changeRequestIds"/> whose latest version has a
    /// preview; nothing for another person's request, one outside the caller's request scope, or a missing one.
    /// </returns>
    public async Task<IReadOnlyList<RequestPreviewStatusDto>> ListLatestOfMineAsync(IReadOnlyCollection<int> changeRequestIds, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadPreviews);
        ArgumentNullException.ThrowIfNull(changeRequestIds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(changeRequestIds.Count, ChangeRequest.ListMaxCount);
        if (changeRequestIds.Count == 0)
        {
            return [];
        }

        var visible = await requests.ListVisibleAmongAsync(changeRequestIds, visibility.ResolveRequests(), PreviewRunProjections.Owner, cancellationToken).ConfigureAwait(false);
        var latestVersions = visible.Where(r => r.RequesterUserId == user.UserId).ToDictionary(r => r.ChangeRequestId, r => r.VersionCount);
        if (latestVersions.Count == 0)
        {
            return [];
        }

        var newest = await runs.ListLatestForVersionsAsync(latestVersions, PreviewRunProjections.Latest, cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        return [.. newest.Select(r => new RequestPreviewStatusDto(r.ChangeRequestId, r.VersionNumber, PreviewRun.StatusAt(r.Status, r.ExpiresAtUtc, now)))];
    }

    // Only words the request page, from the token's roles: QueueAsync still asks Entra ID. The requester wrote every version.
    internal static string? QueueRefusal(IAuthorizer authorizer, bool isRequester, ChangeRequestStatus status) =>
        !isRequester ? PreviewErrorCodes.NotAuthor
        : !ChangeRequest.OpenStatuses.Contains(status) ? PreviewErrorCodes.NotAllowedInStatus
        : !authorizer.IsAllowed(AppAction.RequestPreview) ? PreviewErrorCodes.RoleNotAllowed
        : null;

    // NotFound alike for a missing request and a hidden one, before any Forbidden: the answer says nothing about the id.
    private async Task<PreviewTarget> GetVisibleTargetAsync(int changeRequestId, int versionNumber, RequestScope scope, CancellationToken cancellationToken) =>
        await requests.GetVisibleAsync(changeRequestId, scope, PreviewRunProjections.Target(versionNumber), cancellationToken).ConfigureAwait(false) ?? throw RequestNotFound();

    private static DomainException RequestNotFound() =>
        new(PreviewErrorCodes.RequestNotFound, DomainErrorKind.NotFound, "The change request doesn't exist.");

    // A version's hash alone can't tell: a closed request's environment may have moved since, or the version may name another.
    private static bool IsForTarget(DeploymentInputs inputs, PreparedDeployment prepared, PreviewTarget target, ProjectEnvironment environment) =>
        inputs.EnvironmentId == target.EnvironmentId
        && environment.ProjectId == target.ProjectId
        && string.Equals(prepared.StackName.Value, target.StackName, StringComparison.Ordinal)
        && inputs.Scope.SubscriptionId == environment.SubscriptionId
        && ResourceGroupNames.Same(inputs.Scope.ResourceGroupName, environment.ResourceGroup);
}
