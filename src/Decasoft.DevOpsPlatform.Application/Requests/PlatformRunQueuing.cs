using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// The platform runs and the checks after them, inside the caller's transaction: Run queues a run, the job queues the check once
/// the run ends, and the preview job, which carries out both, is woken once the caller committed (docs/17). Never calls Azure.
/// </summary>
public sealed class PlatformRunQueuing(IPlatformRunRepository runs, VerificationQueuing verifications, IPreviewQueueTrigger trigger, TimeProvider time)
{
    /// <summary>A check of an earlier run still open would read Azure while this run deploys, and could settle the request under it.</summary>
    /// <exception cref="DomainException"><see cref="PlatformRunCodes.CheckStillOpen"/>.</exception>
    public async Task RequireNoOpenCheckAsync(int changeRequestId, CancellationToken cancellationToken)
    {
        if (await verifications.GetOpenAsync(changeRequestId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new DomainException(PlatformRunCodes.CheckStillOpen, DomainErrorKind.Conflict, "A check of an earlier run is still open.");
        }
    }

    /// <param name="creationKey">The Run command's key, so a retried command finds what its first attempt queued.</param>
    public void Add(Guid creationKey, ChangeRequestRun run) => runs.Add(PlatformRun.Queue(creationKey, run, time.GetUtcNow()));

    public Task<PlatformRun?> GetForUpdateAsync(int platformRunId, CancellationToken cancellationToken) => runs.GetForUpdateAsync(platformRunId, cancellationToken);

    public Task<bool> AnyOpenAsync(int changeRequestId, CancellationToken cancellationToken) => runs.AnyOpenForRequestAsync(changeRequestId, cancellationToken);

    /// <summary>The request's newest platform run as it reads now; the caller already decided the reader sees the request.</summary>
    public async Task<PlatformRunDto?> ReadLatestAsync(int changeRequestId, CancellationToken cancellationToken)
    {
        var run = await runs.GetLatestForRequestAsync(
            changeRequestId, r => new { r.VersionNumber, r.Attempt, r.Status, r.ExpiresAtUtc, Sent = r.DeploymentSentAtUtc != null, r.Outcome, r.AzureErrorCode }, cancellationToken)
            .ConfigureAwait(false);
        return run is null
            ? null
            : new PlatformRunDto(run.VersionNumber, run.Attempt, PlatformRun.Expiry.StatusAt(run.Status, run.ExpiresAtUtc, time.GetUtcNow()), run.Sent, run.Outcome, run.AzureErrorCode);
    }

    /// <summary>
    /// Queues the check of the run that just ended. A check still open takes no place from it: it read Azure before the run ended,
    /// so the new one replaces it.
    /// </summary>
    /// <param name="creationKey">Derived from the run's, so a retried finish finds what its first attempt queued.</param>
    public async Task QueueCheckAsync(Guid creationKey, ChangeRequest request, int requestedByUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await verifications.GetOpenAsync(request.Id, cancellationToken).ConfigureAwait(false) is { } open)
        {
            open.Supersede(open.Version, time.GetUtcNow());
        }

        verifications.Add(creationKey, request, requestedByUserId);
    }

    /// <summary>After the commit: a pass of this process takes what was queued.</summary>
    public void Wake() => trigger.RequestRun();
}
