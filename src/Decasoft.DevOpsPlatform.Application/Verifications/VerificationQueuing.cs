using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Application.Verifications;

/// <summary>
/// Queues a verification of a request's latest run inside the command's transaction, and wakes the preview job once it committed:
/// the job runs verifications too, under the same lease (docs/17). Never calls Azure.
/// </summary>
public sealed class VerificationQueuing(IRunVerificationRepository verifications, IPlatformRunRepository platformRuns, IPreviewQueueTrigger trigger, TimeProvider time)
{
    /// <param name="creationKey">The command's key, so a retried command finds what its first attempt queued.</param>
    public void Add(Guid creationKey, ChangeRequest request, int requestedByUserId)
    {
        ArgumentNullException.ThrowIfNull(request);
        verifications.Add(RunVerification.Queue(
            creationKey, request.Id, request.VersionCount, request.LatestVersionRuns, request.LatestBundleHash ?? string.Empty, requestedByUserId, time.GetUtcNow()));
    }

    /// <summary>
    /// The request's verification still waiting or running; one whose row is open past its expiry is finished as not finished
    /// first, so it no longer holds the request's open slot.
    /// </summary>
    public async Task<RunVerification?> GetOpenAsync(int changeRequestId, CancellationToken cancellationToken)
    {
        var open = await verifications.GetOpenForRequestForUpdateAsync(changeRequestId, cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        if (open is null || open.IsOpenAt(now))
        {
            return open;
        }

        open.Expire(open.Version, now);
        return null;
    }

    /// <summary>
    /// While a platform run of the request is queued or deploying, only the check after it reads Azure (DOP-170). A run past its
    /// expiry no longer holds it, as the page reads it. When its end queues the check after it, that check replaces one queued
    /// meanwhile; a run no pass took queues none.
    /// </summary>
    /// <exception cref="DomainException"><see cref="PlatformRunCodes.RunInProgress"/>.</exception>
    public async Task RequireNoPlatformRunAsync(int changeRequestId, CancellationToken cancellationToken)
    {
        if (await platformRuns.AnyOpenForRequestAsync(changeRequestId, time.GetUtcNow(), cancellationToken).ConfigureAwait(false))
        {
            throw new DomainException(PlatformRunCodes.RunInProgress, DomainErrorKind.Rule, "A platform run of the request is in progress; its own check follows it.");
        }
    }

    /// <summary>After the commit: a pass of this process takes what was queued.</summary>
    public void Wake() => trigger.RequestRun();
}
