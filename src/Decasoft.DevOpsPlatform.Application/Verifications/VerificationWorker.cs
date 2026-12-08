using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Verifications;

/// <summary>
/// The verification steps of the preview job's pass (docs/17): it claims under the preview job's lease, reads Azure, and records
/// the result, each step in its own scope. On the host's stopping token or a lost lease it writes nothing: the next pass takes the
/// verification again, or its expiry finishes it as not finished.
/// </summary>
public sealed partial class VerificationWorker(IBackgroundOperationRunner runner, TimeProvider time, ILogger<VerificationWorker> logger)
{
    public Task<ClaimedVerification?> ClaimNextAsync(Guid claimKey, IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken) =>
        runner.RunAsync<VerificationRuns, ClaimedVerification?>((runs, ct) => runs.ClaimNextAsync(claimKey, skippedIds, ct), cancellationToken);

    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        runner.RunAsync<VerificationRuns, DateTimeOffset?>((runs, ct) => runs.GetEarliestOpenExpiryAsync(ct), cancellationToken);

    /// <summary>The Azure reads end by the verification's expiry and within half the lease, renewed just before the claim.</summary>
    /// <returns>Whether the result or the failure was recorded; false leaves it running for a later pass or its expiry.</returns>
    internal async Task<bool> VerifyOneAsync(ClaimedVerification claimed, JobRunLease lease, JobLeaseTiming leaseTiming, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claimed);
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(leaseTiming);
        var allowed = claimed.ExpiresAtUtc - time.GetUtcNow();
        var callTime = TimeSpan.FromTicks(Math.Clamp(allowed.Ticks, 0, (leaseTiming.Duration / 2).Ticks));
        using var deadline = new CancellationTokenSource(callTime, time);
        using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);

        string? failureCode = null;
        string? azureErrorCode = null;
        VerificationReading? reading = null;
        try
        {
            reading = await runner.RunAsync<VerificationExecution, VerificationReading>((execution, ct) => execution.RunAsync(claimed, ct), call.Token).ConfigureAwait(false);
        }
        catch (VerificationFailedException error) when (!cancellationToken.IsCancellationRequested)
        {
            failureCode = error.FailureCode;
            azureErrorCode = error.AzureErrorCode;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            failureCode = VerificationFailureCodes.TimedOut;
        }
        catch (DomainException error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
        {
            // A refusal of the gate or the stored deployment: the platform's own code, never Azure text.
            failureCode = error.Code;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
        {
            // Never the message: an unexpected Azure exception's message can carry what the template holds.
            failureCode = VerificationFailureCodes.Error;
            LogCrashed(logger, claimed.RunVerificationId, error.GetType().Name);
        }

        if (reading is not null)
        {
            await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var recorded = await runner.RunAsync<VerificationResults, bool>(
                    (results, ct) => results.RecordAsync(claimed.RunVerificationId, claimed.Version, reading, ct), cancellationToken).ConfigureAwait(false);
                if (recorded)
                {
                    LogVerified(logger, claimed.RunVerificationId, reading.Changes.Count);
                }
                else
                {
                    LogAlreadyFinished(logger, claimed.RunVerificationId);
                }

                return true;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
            {
                failureCode = error is DomainException { Code: var code } ? code : VerificationFailureCodes.Error;
                LogResultNotRecorded(logger, claimed.RunVerificationId, failureCode, error.GetType().Name);
            }
        }

        LogCouldNotVerify(logger, claimed.RunVerificationId, failureCode ?? VerificationFailureCodes.Error, azureErrorCode);
        await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await runner.RunAsync<VerificationResults>(
                (results, ct) => results.FailAsync(claimed.RunVerificationId, claimed.Version, failureCode ?? VerificationFailureCodes.Error, azureErrorCode, ct), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
        {
            LogNotRecorded(logger, claimed.RunVerificationId, error.GetType().Name);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Verification {RunVerificationId} recorded {ChangeCount} changes Azure predicted.")]
    private static partial void LogVerified(ILogger logger, int runVerificationId, int changeCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Verification {RunVerificationId} was already finished when its result came; the result was not recorded.")]
    private static partial void LogAlreadyFinished(ILogger logger, int runVerificationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Verification {RunVerificationId} could not verify: {FailureCode} (Azure error code {AzureErrorCode}).")]
    private static partial void LogCouldNotVerify(ILogger logger, int runVerificationId, string failureCode, string? azureErrorCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Verification {RunVerificationId} failed with {ErrorType}.")]
    private static partial void LogCrashed(ILogger logger, int runVerificationId, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Verification {RunVerificationId} could not record its result after Azure answered: {FailureCode} ({ErrorType}).")]
    private static partial void LogResultNotRecorded(ILogger logger, int runVerificationId, string failureCode, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Verification {RunVerificationId} could not be recorded: {ErrorType}; the next pass takes it again, or it reads as not finished once it expires.")]
    private static partial void LogNotRecorded(ILogger logger, int runVerificationId, string errorType);
}
