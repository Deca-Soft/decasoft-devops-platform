using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>A platform run the job has taken; <see cref="Version"/> is what its next write expects.</summary>
/// <param name="RunKey">The Run command's key, which the stack's tag carries.</param>
/// <param name="Deployment">The version's stored deployment, which its approved preview kept; null when there is none with the run's hash.</param>
/// <param name="Expired">It was open at its expiry, so the pass only finishes it as not finished.</param>
public sealed record ClaimedPlatformRun(
    int PlatformRunId, int ChangeRequestId, int Version, Guid RunKey, string BundleHash, int RequestedByUserId, string? Deployment, bool DeploymentSent, bool Expired);

/// <param name="SentNow">This step sent the deployment, which Azure accepted.</param>
/// <param name="Progress">The stack as Azure holds it after the step; null when it doesn't hold this run's deployment.</param>
public sealed record PlatformRunStep(bool SentNow, DeploymentProgress? Progress);

/// <summary>
/// The job's claim of platform runs, in its own transaction and safe to repeat after a lost commit. Job-only: it takes no
/// authorizer, and no page runs it. It changes no request.
/// </summary>
public sealed class PlatformRunJobRuns(IPlatformRunRepository runs, IPreviewRunRepository previews, IUnitOfWork unitOfWork, TimeProvider time)
{
    /// <param name="claimKey">New for each claim, so a retried claim returns the run it took instead of taking another.</param>
    /// <param name="skippedIds">Runs this pass already stepped, so one Azure is still deploying waits for the next pass.</param>
    public async Task<ClaimedPlatformRun?> ClaimNextAsync(Guid claimKey, IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(skippedIds);
        ClaimedPlatformRun? claimed = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                claimed = null;
                var now = time.GetUtcNow();
                var taken = await runs.GetForUpdateByClaimKeyAsync(claimKey, ct).ConfigureAwait(false)
                    ?? await runs.GetNextToTakeForUpdateAsync(skippedIds, ct).ConfigureAwait(false);
                if (taken is null)
                {
                    return;
                }

                var expired = taken.ClaimKey != claimKey && now >= taken.ExpiresAtUtc;
                if (!expired && taken.ClaimKey != claimKey)
                {
                    taken.Start(taken.Version, claimKey, now);
                }

                var stored = await previews.GetLatestForVersionAsync(
                    taken.ChangeRequestId, taken.VersionNumber, r => new StoredDeployment(r.BundleHash, r.Deployment), ct).ConfigureAwait(false);
                claimed = new ClaimedPlatformRun(
                    taken.Id, taken.ChangeRequestId, taken.Version, taken.CreationKey, taken.BundleHash, taken.RequestedByUserId,
                    stored is not null && string.Equals(stored.BundleHash, taken.BundleHash, StringComparison.Ordinal) ? stored.Deployment : null,
                    taken.DeploymentSentAtUtc is not null, expired);
            },
            cancellationToken).ConfigureAwait(false);
        return claimed;
    }

    /// <summary>When the first run still queued or running expires, or already expired.</summary>
    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) => runs.GetEarliestOpenExpiryAsync(cancellationToken);

    private sealed record StoredDeployment(string BundleHash, string Deployment);
}

/// <summary>
/// The Azure step of a taken platform run, as the execution identity: reads the stack, sends the deployment once if the stack doesn't
/// hold this run's, and reads it again. No write to the database: the job records what it returns.
/// </summary>
public sealed class PlatformRunExecution(TemplateGate gate, IDeploymentExecutor executor)
{
    /// <exception cref="Domain.Common.DomainException"><see cref="PlatformRunCodes.BundleChanged"/>: the approved deployment no longer rebuilds to its hash.</exception>
    /// <exception cref="ExecutionFailedException">As <see cref="IDeploymentExecutor.StartAsync"/> and <see cref="IDeploymentExecutor.ReadAsync"/>.</exception>
    public async Task<PlatformRunStep> StepAsync(ClaimedPlatformRun claimed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claimed);
        if (claimed.Deployment is null)
        {
            throw new Domain.Common.DomainException(PlatformRunCodes.BundleChanged, Domain.Common.DomainErrorKind.Conflict, "The approved deployment is no longer stored.");
        }

        var bundle = PlatformRunChecks.RebuildBundle(gate, claimed.Deployment, claimed.BundleHash);
        var progress = await executor.ReadAsync(bundle, claimed.RunKey, cancellationToken).ConfigureAwait(false);
        // A stack already tagged with this run holds the deployment an earlier pass sent: it is followed, never sent twice.
        if (progress is not null || claimed.DeploymentSent)
        {
            return new PlatformRunStep(SentNow: progress is not null && !claimed.DeploymentSent, progress);
        }

        await executor.StartAsync(bundle, claimed.RunKey, cancellationToken).ConfigureAwait(false);
        return new PlatformRunStep(SentNow: true, await executor.ReadAsync(bundle, claimed.RunKey, cancellationToken).ConfigureAwait(false) ?? new DeploymentProgress(null, null));
    }
}

/// <summary>
/// The job's writes of a platform run (DOP-170), acting for the Admin who pressed Run: that Azure accepted the deployment, and the
/// run's end. The end writes <c>run_finished</c> with the outcome and settles the request: approved again when nothing reached
/// Azure, Failed when the deployment failed, and otherwise in Run with the check after the run queued.
/// </summary>
public sealed class PlatformRunResults(
    IUnitOfWork unitOfWork, IAuditEntryRepository audit, IChangeRequestRepository requests, PlatformRunQueuing queue, IJobActor actor, IRequestEventPublisher events, TimeProvider time)
{
    /// <returns>The run's version after the write, or the one given when another write came first.</returns>
    public async Task<int> MarkSentAsync(int platformRunId, int expectedVersion, CancellationToken cancellationToken)
    {
        var version = expectedVersion;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                version = expectedVersion;
                var run = await queue.GetForUpdateAsync(platformRunId, ct).ConfigureAwait(false);
                if (run is { Status: PlatformRunStatus.Running, DeploymentSentAtUtc: null } && run.Version == expectedVersion)
                {
                    run.MarkSent(run.Version, time.GetUtcNow());
                    version = run.Version;
                }
            },
            cancellationToken).ConfigureAwait(false);
        return version;
    }

    /// <summary>Keyed by a key derived from the run's, so a repeat, or a re-run after a lost commit, records the end once.</summary>
    /// <param name="outcome">How it ended; null finishes a run open at its expiry as not finished.</param>
    /// <returns>Whether this call recorded the end: false when the run had already ended.</returns>
    public async Task<bool> FinishAsync(ClaimedPlatformRun claimed, string? outcome, string? azureErrorCode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claimed);
        actor.ActAs(claimed.RequestedByUserId);
        var finishKey = FinishKeyOf(claimed.RunKey);
        var ended = false;
        var checkQueued = false;
        var result = await KeyedRequestCommand.RunStepAsync(
            unitOfWork,
            audit,
            new StepKey(finishKey, AuditEntry.ChangeRequestRunFinished, claimed.ChangeRequestId, claimed.RequestedByUserId),
            async (_, ct) =>
            {
                ended = true;
                return new KeyedOutcome(await requests.GetForUpdateAsync(claimed.ChangeRequestId, ct).ConfigureAwait(false) is { } request
                    ? new ChangedRequest(request.Version, request.RequesterUserId) : null, []);
            },
            async ct =>
            {
                ended = false;
                checkQueued = false;
                var run = await queue.GetForUpdateAsync(claimed.PlatformRunId, ct).ConfigureAwait(false);
                if (run is null || !PlatformRun.Expiry.IsOpen(run.Status))
                {
                    return KeyedOutcome.Nothing;
                }

                var now = time.GetUtcNow();
                if (outcome is null)
                {
                    run.Expire(run.Version, now);
                }
                else
                {
                    run.Finish(run.Version, outcome, azureErrorCode, now);
                }

                var request = await requests.GetForUpdateWithRunsAsync(claimed.ChangeRequestId, ct).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
                audit.Add(AuditEntry.RequestRunFinished(finishKey, claimed.RequestedByUserId, request, run.Outcome!, now));
                ended = true;
                if (request.Status != ChangeRequestStatus.Run)
                {
                    return KeyedOutcome.Nothing;
                }

                if (PlatformRunCodes.LeftAzureUnchanged(run.Outcome!))
                {
                    request.ReturnUnrun(request.Version);
                }
                else
                {
                    if (run.Outcome == PlatformRunCodes.DeploymentFailed)
                    {
                        request.MarkFailed(request.Version);
                    }

                    await queue.QueueCheckAsync(finishKey, request, claimed.RequestedByUserId, ct).ConfigureAwait(false);
                    checkQueued = true;
                }

                return new KeyedOutcome(new ChangedRequest(request.Version, request.RequesterUserId), []);
            },
            otherwise: null,
            cancellationToken).ConfigureAwait(false);
        if (checkQueued)
        {
            queue.Wake();
        }

        events.PublishVerificationChanged(claimed.ChangeRequestId);
        if (result.Changed is { } changed)
        {
            events.PublishRequestChanged(claimed.ChangeRequestId, changed.Version, changed.RequesterUserId);
        }

        return ended;
    }

    /// <summary>The end's own key: the start's entry holds the run's key, and the ledger keeps one entry per key.</summary>
    internal static Guid FinishKeyOf(Guid runKey)
    {
        Span<byte> input = stackalloc byte[17];
        runKey.TryWriteBytes(input);
        input[16] = 0x46;
        Span<byte> hash = stackalloc byte[System.Security.Cryptography.SHA256.HashSizeInBytes];
        System.Security.Cryptography.SHA256.HashData(input, hash);
        return new Guid(hash[..16]);
    }
}
