using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Jobs;

public enum LeasedPassEnd
{
    Ran = 0,
    LeaseHeldElsewhere = 1,
    LeaseLost = 2,
}

/// <summary>
/// One pass of a background job under its own <c>JobLeases</c> row: takes the lease, runs the work, stops it at a lost lease,
/// and always releases. The work checks the lease before each write step through <see cref="JobRunLease.EnsureHeldAsync"/>.
/// </summary>
internal sealed partial class LeasedJobPass(IBackgroundOperationRunner runner, TimeProvider time, ILogger logger)
{
    // Long enough for one UPDATE, short enough not to hold a host's shutdown.
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);

    public async Task<LeasedPassEnd> RunAsync(string leaseName, JobLeaseTiming leaseTiming, Func<JobRunLease, CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseName);
        ArgumentNullException.ThrowIfNull(leaseTiming);
        ArgumentNullException.ThrowIfNull(work);

        var lease = new JobRunLease(runner, time, leaseTiming, leaseName);
        var attempt = await lease.TryAcquireAsync(cancellationToken).ConfigureAwait(false);
        if (!attempt.Acquired)
        {
            LogLeaseHeldElsewhere(logger, leaseName, attempt.HeldUntilUtc);
            return LeasedPassEnd.LeaseHeldElsewhere;
        }

        try
        {
            await work(lease, cancellationToken).ConfigureAwait(false);
            return LeasedPassEnd.Ran;
        }
        catch (DomainException error) when (JobRunLease.IsLost(error))
        {
            LogLeaseLost(logger, leaseName, lease.LostCause ?? error.Code);
            return LeasedPassEnd.LeaseLost;
        }
        finally
        {
            // Not the pass's token: a stopping host still releases, so another process needn't wait for the lease to expire.
            using var releaseTimeout = new CancellationTokenSource(ReleaseTimeout, time);
            await ReleaseAsync(lease, leaseName, releaseTimeout.Token).ConfigureAwait(false);
        }
    }

    private async Task ReleaseAsync(JobRunLease lease, string leaseName, CancellationToken releaseToken)
    {
        try
        {
            await lease.ReleaseAsync(releaseToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException || releaseToken.IsCancellationRequested)
        {
            LogLeaseNotReleased(logger, leaseName, error.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {LeaseName} skipped: another process holds its job lease until {HeldUntilUtc}.")]
    private static partial void LogLeaseHeldElsewhere(ILogger logger, string leaseName, DateTimeOffset? heldUntilUtc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {LeaseName} stopped before its next write: the job lease is no longer this pass's ({Cause}).")]
    private static partial void LogLeaseLost(ILogger logger, string leaseName, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {LeaseName} could not release its job lease: {ErrorType}; another process can run once it expires.")]
    private static partial void LogLeaseNotReleased(ILogger logger, string leaseName, string errorType);
}
