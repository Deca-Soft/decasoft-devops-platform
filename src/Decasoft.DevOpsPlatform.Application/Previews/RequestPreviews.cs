using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Previews;

/// <param name="CreationKey">Created by the caller once per command, so a retried command finds the run it already queued.</param>
public sealed record QueuePreviewCommand(int ChangeRequestId, int VersionNumber, Guid CreationKey);

/// <summary>
/// Queues a what-if preview of a request version and reads its latest result. The preview job makes the Azure call later,
/// after the run and its audit entry are committed together.
/// </summary>
public sealed class RequestPreviews(
    IPreviewRunRepository runs,
    IChangeRequestRepository requests,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    TemplateGate gate,
    IPreviewQueueTrigger trigger,
    IAuthorizer authorizer,
    IActionGuard guard,
    ICurrentUser user,
    TimeProvider time)
{
    /// <param name="inputs">What the version's bundle was built from; the bundle rebuilt from them must hash to the version's bundle hash.</param>
    /// <param name="settings">The stack settings of that bundle.</param>
    /// <returns>The run's id; the same id for a command repeated with the same <see cref="QueuePreviewCommand.CreationKey"/>.</returns>
    /// <exception cref="DomainException">
    /// A refusal of the gate or the parameters; <see cref="PreviewErrorCodes.NotAuthor"/> when the current user didn't write the
    /// version; <see cref="PreviewErrorCodes.BundleMismatch"/> when the inputs aren't the version's.
    /// </exception>
    public async Task<int> QueueAsync(QueuePreviewCommand command, DeploymentInputs inputs, StackSettings settings, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.RequestPreview, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(settings);
        if (inputs.RequestId != command.ChangeRequestId)
        {
            throw new DomainException(PreviewErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "The deployment is for another request.");
        }

        var bundleHash = ApprovalBundle.Create(PreparedDeployment.Prepare(gate, inputs), settings, DeploymentScriptGenerator.Version).Sha256;
        var deployment = PreviewDeployment.Write(inputs, settings);
        var actor = user.UserId;

        var previewRunId = 0;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                // A retry after a commit whose answer was lost finds the run the first attempt wrote.
                if (await runs.GetForUpdateByCreationKeyAsync(command.CreationKey, ct).ConfigureAwait(false) is { } queued)
                {
                    previewRunId = queued.Id;
                    return;
                }

                var target = await requests.GetAsync(command.ChangeRequestId, PreviewRunProjections.Target(command.VersionNumber), ct).ConfigureAwait(false)
                    ?? throw new DomainException(PreviewErrorCodes.RequestNotFound, DomainErrorKind.NotFound, "The change request doesn't exist.");
                var version = target.Version
                    ?? throw new DomainException(PreviewErrorCodes.VersionNotFound, DomainErrorKind.NotFound, "The change request has no such version.");
                if (version.AuthorUserId != actor)
                {
                    throw new DomainException(PreviewErrorCodes.NotAuthor, DomainErrorKind.Forbidden, "Only the person who wrote a version previews it.");
                }

                if (!string.Equals(version.BundleHash, bundleHash, StringComparison.Ordinal))
                {
                    throw new DomainException(PreviewErrorCodes.BundleMismatch, DomainErrorKind.Conflict, "The deployment is not the one the version's bundle was made from.");
                }

                var now = time.GetUtcNow();
                var run = PreviewRun.Queue(command.CreationKey, command.ChangeRequestId, command.VersionNumber, bundleHash, actor, deployment, now);
                runs.Add(run);
                await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                audit.Add(AuditEntry.PreviewQueued(command.CreationKey, run, now));
                previewRunId = run.Id;
            },
            cancellationToken).ConfigureAwait(false);

        trigger.RequestRun();
        return previewRunId;
    }

    /// <returns>The version's newest run, or null when it has none.</returns>
    /// <exception cref="DomainException">
    /// Forbidden unless the user requested the change or may read every request's previews; NotFound for a missing request.
    /// </exception>
    public async Task<PreviewRunDto?> GetLatestAsync(int changeRequestId, int versionNumber, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadPreviews);
        var target = await requests.GetAsync(changeRequestId, PreviewRunProjections.Target(versionNumber), cancellationToken).ConfigureAwait(false)
            ?? throw new DomainException(PreviewErrorCodes.RequestNotFound, DomainErrorKind.NotFound, "The change request doesn't exist.");

        // Resource IDs name what a project has; a requester reads only their own requests' previews.
        if (target.RequesterUserId != user.UserId && !authorizer.IsAllowed(AppAction.ReadAnyRequestPreview))
        {
            throw new DomainException(AuthErrorCodes.Forbidden, DomainErrorKind.Forbidden, "Only the requester and the approvers read a request's previews.");
        }

        var row = await runs.GetLatestForVersionAsync(changeRequestId, versionNumber, PreviewRunProjections.Row, cancellationToken).ConfigureAwait(false);
        return row?.ToDto(time.GetUtcNow());
    }
}
