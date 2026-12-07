using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <param name="CreationKey">Created by the page once per click: a retried command finds the request its first attempt made.</param>
public sealed record CreateChangeRequestCommand(Guid CreationKey, int EnvironmentId, string BlueprintKey, string InstanceName);

/// <param name="CreationKey">Created by the page once per click: a retried command finds the version its first attempt added.</param>
public sealed record AddRequestVersionCommand(Guid CreationKey, int ChangeRequestId, int ExpectedVersion);

/// <param name="CommandKey">Created by the page once per click: a repeated command changes nothing again.</param>
public sealed record ChangeRequestStepCommand(Guid CommandKey, int ChangeRequestId, int ExpectedVersion);

/// <summary>A request outside the caller's request scope reads as not found, to every command as to a read.</summary>
public sealed class ChangeRequestDrafts(
    IChangeRequestRepository requests,
    IProjectRepository projects,
    IProjectEnvironmentRepository environments,
    IProjectMemberRepository members,
    IPreviewRunRepository previews,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    TemplateGate gate,
    IAuthorizer authorizer,
    IActionGuard guard,
    IVisibleScopeResolver visibility,
    ICurrentUser user,
    RequestNotifications notifications,
    IRequestEventPublisher events,
    TimeProvider time)
{
    private static readonly IReadOnlyList<int> NoOne = [];

    /// <returns>The request's id; the same id for a command repeated with its key.</returns>
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.EnvironmentNotFound"/> also for an environment of a project the user isn't a member
    /// of; <see cref="DeploymentErrorCodes.BlueprintUnknown"/>; <see cref="ChangeRequestErrorCodes.StackHasOpenRequest"/>;
    /// <see cref="ChangeRequestErrorCodes.CreationKeyInUse"/>; a stack name Azure would refuse.
    /// </exception>
    public async Task<int> CreateAsync(CreateChangeRequestCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.DraftRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        if (!BlueprintRegistry.All.Any(blueprint => string.Equals(blueprint.Key, command.BlueprintKey, StringComparison.Ordinal)))
        {
            throw new DomainException(DeploymentErrorCodes.BlueprintUnknown, DomainErrorKind.NotFound, "No blueprint has that key.");
        }

        var scope = visibility.ResolveRequests(roles);
        var actor = user.UserId;
        for (var attempt = 1; ; attempt++)
        {
            var requestId = 0;
            int? changedVersion = null;
            string? stackKey = null;
            try
            {
                await unitOfWork.ExecuteInTransactionAsync(
                    async ct =>
                    {
                        // A retry after a commit whose answer was lost finds the request the first attempt made.
                        if (await requests.GetForUpdateByCreationKeyAsync(command.CreationKey, ct).ConfigureAwait(false) is { } existing)
                        {
                            requestId = await SameCreateAsync(existing, command, actor, ct).ConfigureAwait(false);
                            return;
                        }

                        var environment = await environments.GetForUpdateAsync(command.EnvironmentId, ct).ConfigureAwait(false);
                        if (environment is null || !await SeesProjectAsync(environment.ProjectId, scope, ct).ConfigureAwait(false))
                        {
                            throw ChangeRequest.EnvironmentNotFoundError();
                        }

                        var project = await projects.GetForUpdateAsync(environment.ProjectId, ct).ConfigureAwait(false) ?? throw ChangeRequest.EnvironmentNotFoundError();
                        var request = ChangeRequest.Create(command.CreationKey, project, environment.Id, command.BlueprintKey, command.InstanceName, actor);
                        stackKey = request.StackKey;
                        if (await requests.AnyOpenOnStackAsync(environment.Id, request.StackKey, ct).ConfigureAwait(false))
                        {
                            throw StackHasOpenRequest();
                        }

                        environment.HoldForNewChangeRequest();
                        requests.Add(request);
                        await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                        audit.Add(AuditEntry.RequestCreated(command.CreationKey, actor, request, time.GetUtcNow()));
                        requestId = request.Id;
                        changedVersion = request.Version;
                    },
                    cancellationToken).ConfigureAwait(false);
                PublishChanged(requestId, changedVersion);
                return requestId;
            }
            catch (DomainException error) when (error.Code is PersistenceErrorCodes.DuplicateKey or PersistenceErrorCodes.ConcurrencyConflict)
            {
                // Only this command's own key counts as done; another request taking the stack meanwhile is a refusal.
                if (await requests.GetForUpdateByCreationKeyAsync(command.CreationKey, cancellationToken).ConfigureAwait(false) is { } made)
                {
                    return await SameCreateAsync(made, command, actor, cancellationToken).ConfigureAwait(false);
                }

                if (stackKey is not null && await requests.AnyOpenOnStackAsync(command.EnvironmentId, stackKey, cancellationToken).ConfigureAwait(false))
                {
                    throw StackHasOpenRequest();
                }

                // Another request on another stack of the environment held it first: its hold, not this request, failed the save.
                if (error.Code != PersistenceErrorCodes.ConcurrencyConflict || attempt > 1)
                {
                    throw;
                }
            }
        }
    }

    /// <param name="inputs">What the version deploys; the platform hashes its approval bundle, with the script generator's version.</param>
    /// <returns>The new version's number; the same number for a command repeated with its key.</returns>
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NotFound"/>; <see cref="ChangeRequestErrorCodes.NotRequester"/>;
    /// <see cref="ChangeRequestErrorCodes.ReferenceInvalid"/> for inputs of another request;
    /// <see cref="ChangeRequestErrorCodes.DeploymentMismatch"/> for inputs of another stack, environment or group;
    /// <see cref="ChangeRequestErrorCodes.VersionConflict"/>, also when another version was added meanwhile; a refusal of the
    /// gate, the parameters or <see cref="DeploymentScriptGenerator.DemandDeployable"/>.
    /// </exception>
    public async Task<int> AddVersionAsync(AddRequestVersionCommand command, DeploymentInputs inputs, StackSettings settings, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.DraftRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(settings);
        if (inputs.RequestId != command.ChangeRequestId)
        {
            throw new DomainException(ChangeRequestErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "The deployment is for another request.");
        }

        var prepared = PreparedDeployment.Prepare(gate, inputs);
        DeploymentScriptGenerator.DemandDeployable(prepared, settings);
        var bundleHash = ApprovalBundle.Create(prepared, settings, DeploymentScriptGenerator.Version).Sha256;
        IReadOnlyList<ParameterSource> parameters = [.. prepared.Blueprint.Fields.Select(field => new ParameterSource(field.Name, ParameterProvenance.Person))];
        var scope = visibility.ResolveRequests(roles);
        var actor = user.UserId;
        var attempts = 0;
        var number = 0;
        int? changedVersion = null;
        IReadOnlyList<int> asked = NoOne;
        try
        {
            await unitOfWork.ExecuteInTransactionAsync(
                async ct =>
                {
                    attempts++;
                    changedVersion = null;
                    asked = NoOne;
                    if (await audit.ExistsAsync(command.CreationKey, ct).ConfigureAwait(false))
                    {
                        number = await AddedVersionAsync(command, scope, ct).ConfigureAwait(false);
                        if (attempts > 1)
                        {
                            changedVersion = (await requests.GetVisibleAsync(command.ChangeRequestId, scope, ChangeRequestProjections.RowVersion, ct).ConfigureAwait(false))?.Version;
                            asked = await notifications.AskedToDecideAsync(command.ChangeRequestId, ct).ConfigureAwait(false);
                        }

                        return;
                    }

                    var facts = await requests.GetVisibleAsync(command.ChangeRequestId, scope, ChangeRequestProjections.Facts, ct).ConfigureAwait(false)
                        ?? throw ChangeRequest.NotFoundError();
                    RequireRequester(facts, actor);
                    var request = await requests.GetForUpdateWithVersionsAsync(command.ChangeRequestId, ct).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
                    var environment = await environments.GetForUpdateAsync(request.EnvironmentId, ct).ConfigureAwait(false) ?? throw ChangeRequest.EnvironmentNotFoundError();
                    if (!IsFor(prepared, request, environment))
                    {
                        throw new DomainException(
                            ChangeRequestErrorCodes.DeploymentMismatch, DomainErrorKind.Conflict, "The deployment is not for the request's stack, environment and resource group as they are now.");
                    }

                    var version = request.AddVersion(command.ExpectedVersion, command.CreationKey, actor, bundleHash, parameters, time.GetUtcNow());
                    audit.Add(AuditEntry.RequestVersionAdded(command.CreationKey, actor, request, time.GetUtcNow()));
                    number = version.Number;
                    asked = await notifications.AskedToDecideAsync(command.ChangeRequestId, ct).ConfigureAwait(false);
                    changedVersion = request.Version;
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code is PersistenceErrorCodes.DuplicateKey or PersistenceErrorCodes.ConcurrencyConflict)
        {
            // Two adds that read the same version both take the next number; only a version with this command's key is done.
            if (await requests.GetVisibleAsync(command.ChangeRequestId, scope, ChangeRequestProjections.VersionWithKey(command.CreationKey), cancellationToken).ConfigureAwait(false)
                is { Number: { } added })
            {
                return added;
            }

            throw VersionConflict();
        }

        PublishChanged(command.ChangeRequestId, changedVersion);
        events.PublishNotificationsChanged(asked);
        return number;
    }

    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NotFound"/>; <see cref="ChangeRequestErrorCodes.NotRequester"/>;
    /// <see cref="ChangeRequestErrorCodes.PreviewRequired"/> unless the latest preview of the current version succeeded;
    /// <see cref="ChangeRequestErrorCodes.CreationKeyInUse"/> for a key another command used.
    /// </exception>
    public async Task SubmitAsync(ChangeRequestStepCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.DraftRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        await StepAsync(
            command,
            AuditEntry.ChangeRequestSubmitted,
            visibility.ResolveRequests(roles),
            anyRequester: false,
            endsWait: false,
            async (request, ct) =>
            {
                request.Submit(command.ExpectedVersion);
                var preview = await previews.GetLatestForVersionAsync(request.Id, request.VersionCount, RequestPreviewProjections.Outcome, ct).ConfigureAwait(false);
                if (preview is null
                    || PreviewRun.StatusAt(preview.Status, preview.ExpiresAtUtc, time.GetUtcNow()) != PreviewRunStatus.Succeeded
                    || !string.Equals(preview.BundleHash, request.LatestBundleHash, StringComparison.Ordinal))
                {
                    throw new DomainException(
                        ChangeRequestErrorCodes.PreviewRequired, DomainErrorKind.Rule, "A version is submitted once its latest preview has succeeded (docs/23 §4.4).");
                }

                return AuditEntry.RequestSubmitted(command.CommandKey, user.UserId, request, time.GetUtcNow());
            },
            notifications.AddApprovalNeededAsync,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The requester cancels their own open request; an Admin cancels anyone's, so a request whose requester lost access
    /// doesn't hold its stack for good. The audit entry names whoever cancelled.
    /// </summary>
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NotFound"/>; <see cref="ChangeRequestErrorCodes.NotRequester"/>;
    /// <see cref="ChangeRequestErrorCodes.CreationKeyInUse"/> for a key another command used.
    /// </exception>
    public async Task CancelAsync(ChangeRequestStepCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.DraftRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        await StepAsync(
            command,
            AuditEntry.ChangeRequestCancelled,
            visibility.ResolveRequests(roles),
            anyRequester: roles.Contains(AppRoles.Admin, StringComparer.Ordinal),
            endsWait: true,
            (request, _) =>
            {
                request.Cancel(command.ExpectedVersion);
                return Task.FromResult(AuditEntry.RequestCancelled(command.CommandKey, user.UserId, request, time.GetUtcNow()));
            },
            (request, auditEntryId, _) => Task.FromResult(request.RequesterUserId == user.UserId
                ? NoOne
                : notifications.AddForRequester(request, NotificationType.CancelledByAdmin, auditEntryId)),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The requests the user made that their request scope still sees, newest first.</summary>
    public async Task<ChangeRequestListDto> ListMineAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        var listed = await requests.ListRequestedByAsync(user.UserId, visibility.ResolveRequests(), ChangeRequestProjections.Summary, cancellationToken).ConfigureAwait(false);
        return new ChangeRequestListDto([.. listed.Take(ChangeRequest.ListMaxCount)], listed.Count > ChangeRequest.ListMaxCount);
    }

    /// <exception cref="DomainException"><see cref="ChangeRequestErrorCodes.NotFound"/> for a missing request and a hidden one alike.</exception>
    public async Task<ChangeRequestDetailDto> GetAsync(int changeRequestId, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        return await requests.GetVisibleAsync(changeRequestId, visibility.ResolveRequests(), ChangeRequestProjections.Detail, cancellationToken).ConfigureAwait(false)
            ?? throw ChangeRequest.NotFoundError();
    }

    /// <param name="endsWait">Whether the step ends the request's wait for a decision, so everyone it asked to decide is told.</param>
    /// <param name="notify">Adds the step's notifications once its audit entry is saved, in the same transaction.</param>
    private async Task StepAsync(
        ChangeRequestStepCommand command,
        string action,
        RequestScope scope,
        bool anyRequester,
        bool endsWait,
        Func<ChangeRequest, CancellationToken, Task<AuditEntry>> step,
        Func<ChangeRequest, int, CancellationToken, Task<IReadOnlyList<int>>> notify,
        CancellationToken cancellationToken)
    {
        var actor = user.UserId;
        var attempts = 0;
        int? changedVersion = null;
        IReadOnlyList<int> notified = NoOne;
        try
        {
            await unitOfWork.ExecuteInTransactionAsync(
                async ct =>
                {
                    attempts++;
                    changedVersion = null;
                    notified = NoOne;
                    if (await CommandKeys.EntryOfAsync(audit, command.CommandKey, action, command.ChangeRequestId, actor, ct).ConfigureAwait(false) is { } entryId)
                    {
                        // Only a re-run within this call publishes again. A separate repeat publishes nothing: its first call did, unless
                        // that call's retries gave up after the commit, and then open pages and bells catch up only on their next read.
                        if (attempts > 1)
                        {
                            (changedVersion, notified) = await CommandKeys.ReadReplayAsync(
                                requests, notifications, command.ChangeRequestId, scope, entryId, await WaitEndedAsync(endsWait, command.ChangeRequestId, actor, ct).ConfigureAwait(false), ct)
                                .ConfigureAwait(false);
                        }

                        return;
                    }

                    var facts = await requests.GetVisibleAsync(command.ChangeRequestId, scope, ChangeRequestProjections.Facts, ct).ConfigureAwait(false)
                        ?? throw ChangeRequest.NotFoundError();
                    if (!anyRequester)
                    {
                        RequireRequester(facts, actor);
                    }

                    var request = await requests.GetForUpdateAsync(command.ChangeRequestId, ct).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
                    var entry = await step(request, ct).ConfigureAwait(false);
                    audit.Add(entry);
                    // The notifications name the entry's id, which its insert gives.
                    await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                    notified = [.. await notify(request, entry.Id, ct).ConfigureAwait(false), .. await WaitEndedAsync(endsWait, command.ChangeRequestId, actor, ct).ConfigureAwait(false)];
                    changedVersion = request.Version;
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code is PersistenceErrorCodes.DuplicateKey or PersistenceErrorCodes.ConcurrencyConflict)
        {
            if (!await CommandKeys.RanBeforeAsync(audit, command.CommandKey, action, command.ChangeRequestId, actor, cancellationToken).ConfigureAwait(false))
            {
                throw;
            }

            notified = NoOne;
        }

        PublishChanged(command.ChangeRequestId, changedVersion);
        events.PublishNotificationsChanged(notified);
    }

    private async Task<IReadOnlyList<int>> WaitEndedAsync(bool endsWait, int changeRequestId, int actor, CancellationToken cancellationToken) =>
        endsWait ? await notifications.WaitEndedAsync(changeRequestId, actor, cancellationToken).ConfigureAwait(false) : NoOne;

    // Only once the change committed, and never what changed: an open page of the request reads it again for its own user.
    private void PublishChanged(int changeRequestId, int? changedVersion)
    {
        if (changedVersion is { } version)
        {
            events.PublishRequestChanged(changeRequestId, version);
        }
    }

    private async Task<int> AddedVersionAsync(AddRequestVersionCommand command, RequestScope scope, CancellationToken cancellationToken) =>
        (await requests.GetVisibleAsync(command.ChangeRequestId, scope, ChangeRequestProjections.VersionWithKey(command.CreationKey), cancellationToken).ConfigureAwait(false))?.Number
            ?? throw CommandKeys.InUse();

    private async Task<int> SameCreateAsync(ChangeRequest made, CreateChangeRequestCommand command, int actor, CancellationToken cancellationToken)
    {
        if (made.RequesterUserId != actor || made.EnvironmentId != command.EnvironmentId)
        {
            throw CommandKeys.InUse();
        }

        var project = await projects.GetForUpdateAsync(made.ProjectId, cancellationToken).ConfigureAwait(false) ?? throw CommandKeys.InUse();
        var stackKey = ChangeRequest.StackKeyOf(StackName.For(project.Key, made.EnvironmentId, command.BlueprintKey, command.InstanceName));
        return string.Equals(made.StackKey, stackKey, StringComparison.Ordinal) ? made.Id : throw CommandKeys.InUse();
    }

    private async Task<bool> SeesProjectAsync(int projectId, RequestScope scope, CancellationToken cancellationToken) =>
        scope.Kind switch
        {
            RequestScopeKind.All => true,
            RequestScopeKind.Member => await members.IsMemberAsync(projectId, scope.MemberObjectId!.Value, cancellationToken).ConfigureAwait(false),
            _ => false,
        };

    // A version's hash alone can't tell: the inputs must name the request's own stack and its environment's group as it is now.
    private static bool IsFor(PreparedDeployment prepared, ChangeRequest request, ProjectEnvironment environment) =>
        prepared.EnvironmentId == request.EnvironmentId
        && environment.ProjectId == request.ProjectId
        && string.Equals(prepared.StackName.Value, request.StackName, StringComparison.Ordinal)
        && prepared.Scope.SubscriptionId == environment.SubscriptionId
        && ResourceGroupNames.Same(prepared.Scope.ResourceGroupName, environment.ResourceGroup);

    private static void RequireRequester(RequestFacts facts, int actor)
    {
        if (facts.RequesterUserId != actor)
        {
            throw new DomainException(ChangeRequestErrorCodes.NotRequester, DomainErrorKind.Forbidden, "Only the person who made a request changes it.");
        }
    }

    private static DomainException StackHasOpenRequest() =>
        new(ChangeRequestErrorCodes.StackHasOpenRequest, DomainErrorKind.Conflict, "Another open request already changes this stack.");

    private static DomainException VersionConflict() =>
        new(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The change request changed after it was read.");
}
