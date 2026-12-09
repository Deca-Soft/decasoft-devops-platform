using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Previews;

public enum PreviewPassEnd
{
    Ran = 0,
    LeaseHeldElsewhere = 1,
    LeaseLost = 2,
}

/// <param name="Previewed">Runs this pass took: each finished as succeeded or failed, or left running when neither could be recorded.</param>
/// <param name="RetryAtUtc">
/// For a pass that didn't run or stopped, when trying again can get the lease; for a pass that ran, or whose lease was taken
/// over, when the first run or verification it couldn't take or finish expires, so a pass then stores it as not finished; null
/// otherwise.
/// </param>
/// <param name="Verified">Verifications this pass took, counted as <paramref name="Previewed"/> counts runs.</param>
/// <param name="Deployed">Steps this pass took of platform runs (DOP-170): each sent, read or finished a run.</param>
/// <param name="FollowsDeployment"><paramref name="RetryAtUtc"/> is when a platform run this pass left open is stepped again, not an expiry.</param>
public sealed record PreviewPassResult(PreviewPassEnd End, int Previewed, DateTimeOffset? RetryAtUtc, int Verified = 0, int Deployed = 0, bool FollowsDeployment = false);

/// <summary>
/// One pass of the preview job: under the job lease, takes queued runs, and running runs a stopped pass left, oldest first until
/// none is left, previews each with the preview identity and records the result; then, the same way, the platform runs
/// (<see cref="PlatformRunWorker"/>) and the verifications after a run (<see cref="VerificationWorker"/>). Each step runs in its
/// own scope; a run's Azure call starts only after the run and its audit entry were committed by
/// <see cref="RequestPreviews.QueueAsync"/>. Each recorded result is published to the open request pages of this process. On the
/// host's stopping token or a lost lease it writes nothing: the next pass takes the run again, or its expiry finishes it as not
/// finished.
/// </summary>
public sealed partial class PreviewWorker(
    IBackgroundOperationRunner runner, IRequestEventPublisher events, VerificationWorker verifications, PlatformRunWorker platformRuns, TimeProvider time, ILogger<PreviewWorker> logger)
{
    public const string LeaseName = "request-previews";

    // Long enough for one UPDATE, short enough not to hold a host's shutdown.
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);

    public async Task<PreviewPassResult> RunAsync(JobLeaseTiming leaseTiming, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leaseTiming);

        var lease = new JobRunLease(runner, time, leaseTiming, LeaseName);
        var attempt = await lease.TryAcquireAsync(cancellationToken).ConfigureAwait(false);
        if (!attempt.Acquired)
        {
            LogLeaseHeldElsewhere(logger, attempt.HeldUntilUtc);
            return new PreviewPassResult(PreviewPassEnd.LeaseHeldElsewhere, 0, attempt.HeldUntilUtc);
        }

        var previewed = 0;
        var verified = 0;
        var deployed = 0;
        Dictionary<int, DateTimeOffset> unfinishedExpiries = [];
        Dictionary<int, DateTimeOffset> unfinishedVerifications = [];
        Dictionary<int, DateTimeOffset> deploying = [];
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Due or not: the call after the claim then ends within the lease, so a running run a claim finds is an orphan.
                await lease.RenewAsync(cancellationToken).ConfigureAwait(false);
                var claimKey = Guid.NewGuid();
                var claimed = await runner.RunAsync<PreviewRuns, ClaimedPreview?>(
                    (runs, ct) => runs.ClaimNextAsync(claimKey, unfinishedExpiries.Keys, ct), cancellationToken).ConfigureAwait(false);
                if (claimed is not null)
                {
                    unfinishedExpiries[claimed.PreviewRunId] = claimed.ExpiresAtUtc;
                    if (await PreviewOneAsync(claimed, lease, leaseTiming, cancellationToken).ConfigureAwait(false))
                    {
                        unfinishedExpiries.Remove(claimed.PreviewRunId);
                    }

                    previewed++;
                    continue;
                }

                // Before the verifications: a run's end replaces a check still open, which must not settle the request under it.
                var platformRun = await platformRuns.ClaimNextAsync(claimKey, deploying.Keys, cancellationToken).ConfigureAwait(false);
                if (platformRun is not null)
                {
                    if (await platformRuns.StepOneAsync(platformRun, lease, leaseTiming, cancellationToken).ConfigureAwait(false) is { } stepAgainAt)
                    {
                        deploying[platformRun.PlatformRunId] = stepAgainAt;
                    }
                    else
                    {
                        deploying.Remove(platformRun.PlatformRunId);
                    }

                    deployed++;
                    continue;
                }

                var verification = await verifications.ClaimNextAsync(claimKey, unfinishedVerifications.Keys, cancellationToken).ConfigureAwait(false);
                if (verification is null)
                {
                    var firstExpiry = Earliest(
                        await runner.RunAsync<PreviewRuns, DateTimeOffset?>((runs, ct) => runs.GetEarliestOpenExpiryAsync(ct), cancellationToken).ConfigureAwait(false),
                        await verifications.GetEarliestOpenExpiryAsync(cancellationToken).ConfigureAwait(false),
                        await platformRuns.GetEarliestOpenExpiryAsync(cancellationToken).ConfigureAwait(false),
                        deploying.Count == 0 ? null : deploying.Values.Min());
                    var following = deploying.Count > 0 && firstExpiry == deploying.Values.Min();
                    return new PreviewPassResult(PreviewPassEnd.Ran, previewed, firstExpiry, verified, deployed, following);
                }

                unfinishedVerifications[verification.RunVerificationId] = verification.ExpiresAtUtc;
                if (await verifications.VerifyOneAsync(verification, lease, leaseTiming, cancellationToken).ConfigureAwait(false))
                {
                    unfinishedVerifications.Remove(verification.RunVerificationId);
                }

                verified++;
            }
        }
        catch (DomainException error) when (error.Code == Domain.Jobs.JobLease.LostCode)
        {
            var cause = lease.LostCause ?? error.Code;
            LogLeaseLost(logger, cause);
            // Taken over: the new holder takes what this pass left, but it may stop too. Unconfirmed: the lease is free once it expires.
            var retryAt = cause != JobRunLease.TakenOver ? time.GetUtcNow() + leaseTiming.Duration
                : Earliest(unfinishedExpiries.Values.Concat(unfinishedVerifications.Values).Concat(deploying.Values).Select(expiry => (DateTimeOffset?)expiry).ToArray());
            return new PreviewPassResult(PreviewPassEnd.LeaseLost, previewed, retryAt, verified, deployed);
        }
        finally
        {
            // Not the pass's token: a stopping host still releases, so another process needn't wait for the lease to expire.
            using var releaseTimeout = new CancellationTokenSource(ReleaseTimeout, time);
            await ReleaseAsync(lease, releaseTimeout.Token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The call ends by the run's expiry and within half the lease, renewed just before the claim: a slow
    /// what-if can't outlive the lease or turn a run that already reads as not finished into a success.
    /// </summary>
    /// <returns>Whether the run's result or failure was recorded; false leaves it running for a later pass or its expiry.</returns>
    private async Task<bool> PreviewOneAsync(ClaimedPreview claimed, JobRunLease lease, JobLeaseTiming leaseTiming, CancellationToken cancellationToken)
    {
        var allowed = claimed.ExpiresAtUtc - time.GetUtcNow();
        var callTime = TimeSpan.FromTicks(Math.Clamp(allowed.Ticks, 0, (leaseTiming.Duration / 2).Ticks));
        using var deadline = new CancellationTokenSource(callTime, time);
        using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);

        string? failureCode = null;
        string? azureErrorCode = null;
        PreviewResult? result = null;
        try
        {
            result = await runner.RunAsync<PreviewExecution, PreviewResult>((execution, ct) => execution.RunAsync(claimed, ct), call.Token).ConfigureAwait(false);
        }
        catch (PreviewFailedException error) when (!cancellationToken.IsCancellationRequested)
        {
            failureCode = error.FailureCode;
            azureErrorCode = error.AzureErrorCode;
            LogPreviewFailed(logger, claimed.PreviewRunId, failureCode, azureErrorCode);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            failureCode = PreviewFailureCodes.TimedOut;
            LogPreviewFailed(logger, claimed.PreviewRunId, failureCode, azureErrorCode: null);
        }
        catch (DomainException error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
        {
            // A refusal of the gate, the parameters or the stored deployment: the platform's own code, never Azure text.
            failureCode = error.Code;
            LogPreviewRefused(logger, claimed.PreviewRunId, failureCode);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
        {
            // Never the message: an unexpected Azure exception's message can carry what the template holds.
            failureCode = PreviewFailureCodes.Error;
            LogPreviewCrashed(logger, claimed.PreviewRunId, error.GetType().Name);
        }

        if (result is not null)
        {
            await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await runner.RunAsync<PreviewRuns>((runs, ct) => runs.SucceedAsync(claimed.PreviewRunId, claimed.Version, result, ct), cancellationToken).ConfigureAwait(false);
                LogPreviewed(logger, claimed.PreviewRunId, result.Changes.Count);
                events.PublishPreviewFinished(claimed.ChangeRequestId);
                return true;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
            {
                failureCode = error is DomainException { Code: var code } ? code : PreviewFailureCodes.Error;
                LogResultNotRecorded(logger, claimed.PreviewRunId, failureCode, error.GetType().Name);
            }
        }

        await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
        return await MarkFailedAsync(claimed, failureCode ?? PreviewFailureCodes.Error, azureErrorCode, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> MarkFailedAsync(ClaimedPreview claimed, string failureCode, string? azureErrorCode, CancellationToken cancellationToken)
    {
        try
        {
            await runner.RunAsync<PreviewRuns>(
                (runs, ct) => runs.FailAsync(claimed.PreviewRunId, claimed.Version, failureCode, azureErrorCode, ct), cancellationToken).ConfigureAwait(false);
            events.PublishPreviewFinished(claimed.ChangeRequestId);
            return true;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
        {
            LogNotMarkedFailed(logger, claimed.PreviewRunId, error.GetType().Name);
            return false;
        }
    }

    private static DateTimeOffset? Earliest(params DateTimeOffset?[] expiries) => expiries.Min();

    private async Task ReleaseAsync(JobRunLease lease, CancellationToken releaseToken)
    {
        try
        {
            await lease.ReleaseAsync(releaseToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException || releaseToken.IsCancellationRequested)
        {
            LogLeaseNotReleased(logger, error.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Preview {PreviewRunId} succeeded with {ChangeCount} predicted changes.")]
    private static partial void LogPreviewed(ILogger logger, int previewRunId, int changeCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Preview {PreviewRunId} failed with {FailureCode} (Azure error code {AzureErrorCode}).")]
    private static partial void LogPreviewFailed(ILogger logger, int previewRunId, string failureCode, string? azureErrorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Preview {PreviewRunId} was refused with {FailureCode} before any Azure call.")]
    private static partial void LogPreviewRefused(ILogger logger, int previewRunId, string failureCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview {PreviewRunId} failed with {ErrorType}.")]
    private static partial void LogPreviewCrashed(ILogger logger, int previewRunId, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview {PreviewRunId} could not record its result after Azure answered: {FailureCode} ({ErrorType}).")]
    private static partial void LogResultNotRecorded(ILogger logger, int previewRunId, string failureCode, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview {PreviewRunId} failed and could not be marked Failed: {ErrorType}; the next pass takes it again, or it reads as not finished once it expires.")]
    private static partial void LogNotMarkedFailed(ILogger logger, int previewRunId, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preview job skipped: another process holds the job lease until {HeldUntilUtc}.")]
    private static partial void LogLeaseHeldElsewhere(ILogger logger, DateTimeOffset? heldUntilUtc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Preview job stopped before its next write: the job lease is no longer this pass's ({Cause}).")]
    private static partial void LogLeaseLost(ILogger logger, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Preview job could not release the job lease: {ErrorType}; another process can run once it expires.")]
    private static partial void LogLeaseNotReleased(ILogger logger, string errorType);
}
