using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Application.Verifications;

/// <summary>A verification the job has taken; <see cref="Version"/> is what finishing it expects.</summary>
/// <param name="Deployment">The version's stored deployment, which its approved preview kept; null when there is none with the run's bundle hash.</param>
public sealed record ClaimedVerification(int RunVerificationId, int ChangeRequestId, int Version, string BundleHash, string? Deployment, DateTimeOffset ExpiresAtUtc);

/// <summary>
/// The job's claim of verifications, in its own transaction and safe to repeat after a lost commit. Job-only: it takes no
/// authorizer, and no page runs it. It changes no request, so it needs nobody to act for.
/// </summary>
public sealed class VerificationRuns(
    IRunVerificationRepository verifications, IPreviewRunRepository previews, IUnitOfWork unitOfWork, IRequestEventPublisher events, TimeProvider time)
{
    /// <summary>
    /// Also finishes up to <see cref="RunVerification.ExpiredBatchSize"/> verifications that expired still queued or running as not
    /// finished, as the preview claim does (docs/17); their pages are told.
    /// </summary>
    /// <param name="claimKey">New for each claim, so a retried claim returns the verification it took instead of taking another.</param>
    /// <param name="skippedIds">Verifications this pass took and left running, so one whose result can't be saved isn't run in a loop.</param>
    public async Task<ClaimedVerification?> ClaimNextAsync(Guid claimKey, IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(skippedIds);
        RunVerification? taken = null;
        string? deployment = null;
        List<int> changedRequestIds = [];
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                changedRequestIds = [];
                deployment = null;
                taken = await verifications.GetForUpdateByClaimKeyAsync(claimKey, ct).ConfigureAwait(false);
                if (taken is null)
                {
                    var now = time.GetUtcNow();
                    foreach (var expired in await verifications.ListExpiredOpenForUpdateAsync(now, ct).ConfigureAwait(false))
                    {
                        expired.Expire(expired.Version, now);
                        changedRequestIds.Add(expired.ChangeRequestId);
                    }

                    taken = await verifications.GetNextToTakeForUpdateAsync(now, skippedIds, ct).ConfigureAwait(false);
                    taken?.Start(taken.Version, claimKey, now);
                }

                if (taken is not null)
                {
                    changedRequestIds.Add(taken.ChangeRequestId);
                    var stored = await previews.GetLatestForVersionAsync(
                        taken.ChangeRequestId, taken.VersionNumber, r => new StoredDeployment(r.BundleHash, r.Deployment), ct).ConfigureAwait(false);
                    deployment = stored is not null && string.Equals(stored.BundleHash, taken.BundleHash, StringComparison.Ordinal) ? stored.Deployment : null;
                }
            },
            cancellationToken).ConfigureAwait(false);

        foreach (var changeRequestId in changedRequestIds.Distinct())
        {
            events.PublishVerificationChanged(changeRequestId);
        }

        return taken is null ? null : new ClaimedVerification(taken.Id, taken.ChangeRequestId, taken.Version, taken.BundleHash, deployment, taken.ExpiresAtUtc);
    }

    /// <summary>When the first verification still queued or running expires, or already expired.</summary>
    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) => verifications.GetEarliestOpenExpiryAsync(cancellationToken);

    private sealed record StoredDeployment(string BundleHash, string Deployment);
}
