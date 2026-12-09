using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// The platform run steps of the preview job's pass (DOP-170, docs/17): under the preview job's lease it takes a queued or deploying
/// run, sends its deployment stack once or reads it, and records the end once Azure finished it, each step in its own scope. A
/// deployment Azure is still running is read again on a later pass, so a pass never waits for it and a restarted host picks it up
/// where Azure is. On the host's stopping token or a lost lease it writes nothing.
/// </summary>
public sealed partial class PlatformRunWorker(IBackgroundOperationRunner runner, TimeProvider time, ILogger<PlatformRunWorker> logger)
{
    public Task<ClaimedPlatformRun?> ClaimNextAsync(Guid claimKey, IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken) =>
        runner.RunAsync<PlatformRunJobRuns, ClaimedPlatformRun?>((runs, ct) => runs.ClaimNextAsync(claimKey, skippedIds, ct), cancellationToken);

    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        runner.RunAsync<PlatformRunJobRuns, DateTimeOffset?>((runs, ct) => runs.GetEarliestOpenExpiryAsync(ct), cancellationToken);

    /// <summary>The Azure calls end within half the lease, renewed just before the claim.</summary>
    /// <returns>When to step the run again; null once its end was recorded.</returns>
    internal async Task<DateTimeOffset?> StepOneAsync(ClaimedPlatformRun claimed, JobRunLease lease, JobLeaseTiming leaseTiming, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claimed);
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(leaseTiming);
        if (claimed.Expired)
        {
            return await FinishAsync(claimed, outcome: null, azureErrorCode: null, lease, cancellationToken).ConfigureAwait(false);
        }

        using var deadline = new CancellationTokenSource(leaseTiming.Duration / 2, time);
        using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        PlatformRunStep step;
        try
        {
            await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
            step = await runner.RunAsync<PlatformRunExecution, PlatformRunStep>((execution, ct) => execution.StepAsync(claimed, ct), call.Token).ConfigureAwait(false);
        }
        // Once sent, no failure says Azure is unchanged: the run is followed until Azure ends it or its expiry leaves it to its check.
        catch (ExecutionFailedException error) when (!cancellationToken.IsCancellationRequested && !claimed.DeploymentSent && error.FailureCode != PlatformRunCodes.AzureUnavailable)
        {
            LogNotDeployed(logger, claimed.PlatformRunId, error.FailureCode, error.AzureErrorCode);
            return await FinishAsync(claimed, error.FailureCode, error.AzureErrorCode, lease, cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (!cancellationToken.IsCancellationRequested && !claimed.DeploymentSent && error.Code == PlatformRunCodes.BundleChanged)
        {
            LogNotDeployed(logger, claimed.PlatformRunId, error.Code, azureErrorCode: null);
            return await FinishAsync(claimed, error.Code, azureErrorCode: null, lease, cancellationToken).ConfigureAwait(false);
        }
        catch (ExecutionFailedException error) when (!cancellationToken.IsCancellationRequested)
        {
            LogAzureUnclear(logger, claimed.PlatformRunId, error.AzureErrorCode);
            return Later();
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            LogAzureUnclear(logger, claimed.PlatformRunId, azureErrorCode: null);
            return Later();
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
        {
            // Never the message: an unexpected Azure exception's message can carry what the template holds. The run stays open, and
            // its expiry leaves it to its check.
            LogCrashed(logger, claimed.PlatformRunId, error.GetType().Name);
            return Later();
        }

        if (step.SentNow)
        {
            await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await runner.RunAsync<PlatformRunResults, int>((results, ct) => results.MarkSentAsync(claimed, ct), cancellationToken).ConfigureAwait(false);
                LogSent(logger, claimed.PlatformRunId);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
            {
                // The stack's tag still names this run, so the next pass follows the deployment instead of sending it again.
                LogSentNotRecorded(logger, claimed.PlatformRunId, error.GetType().Name);
            }
        }

        return step.Progress switch
        {
            // The stack holds another deployment now, or can't be found: what this run left in Azure is for its check to say.
            null => await FinishAsync(claimed, PlatformRunCodes.ResultUnknown, azureErrorCode: null, lease, cancellationToken).ConfigureAwait(false),
            { Ended: true, Succeeded: true } => await FinishAsync(claimed, PlatformRunCodes.Succeeded, azureErrorCode: null, lease, cancellationToken).ConfigureAwait(false),
            { Ended: true } failed => await FinishAsync(claimed, PlatformRunCodes.DeploymentFailed, failed.AzureErrorCode, lease, cancellationToken).ConfigureAwait(false),
            _ => Later(),
        };
    }

    private DateTimeOffset Later() => time.GetUtcNow() + PlatformRun.PollInterval;

    private async Task<DateTimeOffset?> FinishAsync(ClaimedPlatformRun claimed, string? outcome, string? azureErrorCode, JobRunLease lease, CancellationToken cancellationToken)
    {
        await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await runner.RunAsync<PlatformRunResults, bool>((results, ct) => results.FinishAsync(claimed, outcome, azureErrorCode, ct), cancellationToken).ConfigureAwait(false);
            LogFinished(logger, claimed.PlatformRunId, outcome ?? "expired", azureErrorCode);
            return null;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
        {
            LogNotRecorded(logger, claimed.PlatformRunId, error.GetType().Name);
            return Later();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Platform run {PlatformRunId}: Azure accepted the deployment.")]
    private static partial void LogSent(ILogger logger, int platformRunId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Platform run {PlatformRunId} ended: {Outcome} (Azure error code {AzureErrorCode}).")]
    private static partial void LogFinished(ILogger logger, int platformRunId, string outcome, string? azureErrorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Platform run {PlatformRunId} did not deploy: {FailureCode} (Azure error code {AzureErrorCode}).")]
    private static partial void LogNotDeployed(ILogger logger, int platformRunId, string failureCode, string? azureErrorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Platform run {PlatformRunId}: Azure's answer was unclear (Azure error code {AzureErrorCode}); the next pass reads the stack again.")]
    private static partial void LogAzureUnclear(ILogger logger, int platformRunId, string? azureErrorCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Platform run {PlatformRunId} failed with {ErrorType}; the next pass tries again.")]
    private static partial void LogCrashed(ILogger logger, int platformRunId, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Platform run {PlatformRunId}: Azure accepted the deployment, which could not be recorded: {ErrorType}; the next pass finds it by the stack's tag.")]
    private static partial void LogSentNotRecorded(ILogger logger, int platformRunId, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Platform run {PlatformRunId} could not record its end: {ErrorType}; the next pass tries again.")]
    private static partial void LogNotRecorded(ILogger logger, int platformRunId, string errorType);
}
