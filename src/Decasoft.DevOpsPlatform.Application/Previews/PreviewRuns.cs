using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;

namespace Decasoft.DevOpsPlatform.Application.Previews;

/// <summary>A run the job has taken; <see cref="Version"/> is what finishing it expects.</summary>
public sealed record ClaimedPreview(int PreviewRunId, int ChangeRequestId, int Version, string BundleHash, string Deployment, DateTimeOffset ExpiresAtUtc);

/// <summary>
/// The preview job's writes, each in its own transaction and safe to repeat after a lost commit. Job-only: it takes no
/// authorizer, and no page runs it. A run it finishes notifies its requester in the same transaction.
/// </summary>
public sealed class PreviewRuns(IPreviewRunRepository runs, IUnitOfWork unitOfWork, RequestNotifications notifications, IRequestEventPublisher events, TimeProvider time)
{
    /// <summary>
    /// Also finishes up to <see cref="PreviewRun.ExpiredBatchSize"/> runs that expired still queued or running as not finished, so
    /// their rows reach the status readers already see and leave the job's index; their pages and requesters are told.
    /// </summary>
    /// <param name="claimKey">New for each claim, so a retried claim returns the run it took instead of taking another.</param>
    /// <param name="skippedRunIds">Runs this pass took and left running, so a run whose result can't be saved isn't previewed in a loop.</param>
    /// <returns>
    /// The oldest run with at least <see cref="PreviewRun.MinimumTimeToStart"/> left, now running: a queued one, or a running one a
    /// stopped pass left; null when there is none.
    /// </returns>
    public async Task<ClaimedPreview?> ClaimNextAsync(Guid claimKey, IReadOnlyCollection<int> skippedRunIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(skippedRunIds);
        PreviewRun? run = null;
        List<PreviewRun> expiredRuns = [];
        List<int> notified = [];
        List<int> finishedRequestIds = [];
        List<(int PreviewRunId, int ChangeRequestId)> expiredByEarlierAttempts = [];
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                expiredByEarlierAttempts.AddRange(expiredRuns.Select(expired => (expired.Id, expired.ChangeRequestId)));
                expiredRuns = [];
                notified = [];
                finishedRequestIds = [];
                run = await runs.GetForUpdateByClaimKeyAsync(claimKey, ct).ConfigureAwait(false);
                if (run is null)
                {
                    var now = time.GetUtcNow();
                    foreach (var expired in await runs.ListExpiredOpenForUpdateAsync(now, ct).ConfigureAwait(false))
                    {
                        expired.Expire(expired.Version, now);
                        notified.AddRange(notifications.AddPreviewFinished(expired));
                        expiredRuns.Add(expired);
                        finishedRequestIds.Add(expired.ChangeRequestId);
                    }

                    run = await runs.GetNextToTakeForUpdateAsync(now, skippedRunIds, ct).ConfigureAwait(false);
                    run?.Start(run.Version, claimKey, now);
                }

                // Runs an attempt whose commit answer was lost finished: the attempt that ended found them finished and published nothing.
                // A run's notification exists only if its finish committed.
                foreach (var (previewRunId, changeRequestId) in expiredByEarlierAttempts.Where(earlier => !expiredRuns.Any(expired => expired.Id == earlier.PreviewRunId)).Distinct())
                {
                    var told = await notifications.NotifiedByPreviewAsync(previewRunId, ct).ConfigureAwait(false);
                    if (told.Count > 0)
                    {
                        finishedRequestIds.Add(changeRequestId);
                        notified.AddRange(told);
                    }
                }
            },
            cancellationToken).ConfigureAwait(false);

        foreach (var changeRequestId in finishedRequestIds.Distinct())
        {
            events.PublishPreviewFinished(changeRequestId);
        }

        events.PublishNotificationsChanged(notified);
        return run is null ? null : new ClaimedPreview(run.Id, run.ChangeRequestId, run.Version, run.BundleHash, run.Deployment, run.ExpiresAtUtc);
    }

    /// <summary>When the first run still queued or running expires, or already expired: one a pass left, or one with too little time to take.</summary>
    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) => runs.GetEarliestOpenExpiryAsync(cancellationToken);

    /// <summary>
    /// Records the result; a run already finished, by a commit whose answer was lost or as not finished at its expiry, is left as it is.
    /// </summary>
    public Task SucceedAsync(int previewRunId, int expectedVersion, PreviewResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        IReadOnlyList<PreviewChange> changes = [.. result.Changes.Select(change => new PreviewChange(change.ResourceId, Map(change.Kind)))];
        return FinishAsync(previewRunId, run => run.Succeed(expectedVersion, changes, time.GetUtcNow()), cancellationToken);
    }

    /// <param name="azureErrorCode">Kept only when it reads as an Azure error code.</param>
    public Task FailAsync(int previewRunId, int expectedVersion, string failureCode, string? azureErrorCode, CancellationToken cancellationToken) =>
        FinishAsync(previewRunId, run => run.Fail(expectedVersion, failureCode, azureErrorCode, time.GetUtcNow()), cancellationToken);

    internal static PreviewChangeKind Map(PredictedChangeKind kind) => kind switch
    {
        PredictedChangeKind.Create => PreviewChangeKind.Create,
        PredictedChangeKind.Delete => PreviewChangeKind.Delete,
        PredictedChangeKind.Deploy => PreviewChangeKind.Deploy,
        PredictedChangeKind.Ignore => PreviewChangeKind.Ignore,
        PredictedChangeKind.Modify => PreviewChangeKind.Modify,
        PredictedChangeKind.NoChange => PreviewChangeKind.NoChange,
        PredictedChangeKind.Unsupported => PreviewChangeKind.Unsupported,
        _ => PreviewChangeKind.Unknown,
    };

    private async Task FinishAsync(int previewRunId, Action<PreviewRun> finish, CancellationToken cancellationToken)
    {
        IReadOnlyList<int> notified = [];
        var attempts = 0;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                attempts++;
                notified = [];
                var run = await runs.GetForUpdateAsync(previewRunId, ct).ConfigureAwait(false)
                    ?? throw new DomainException(PreviewErrorCodes.RunNotFound, DomainErrorKind.NotFound, "The preview doesn't exist.");
                if (run.Status is PreviewRunStatus.Succeeded or PreviewRunStatus.Failed or PreviewRunStatus.NotFinished)
                {
                    // As for the request commands, only a re-run within this call publishes again.
                    if (attempts > 1)
                    {
                        notified = await notifications.NotifiedByPreviewAsync(previewRunId, ct).ConfigureAwait(false);
                    }

                    return;
                }

                finish(run);
                notified = notifications.AddPreviewFinished(run);
            },
            cancellationToken).ConfigureAwait(false);
        events.PublishNotificationsChanged(notified);
    }
}
