using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Notifications;

public enum NotificationCleanupEnd
{
    Ran = 0,
    LeaseHeldElsewhere = 1,
    LeaseLost = 2,
}

public sealed record NotificationCleanupResult(NotificationCleanupEnd End, int Deleted);

/// <summary>
/// One pass of the notification cleanup: under its own job lease, separate from the inventory's, deletes expired notifications
/// in batches, each in its own scope and transaction, until a batch comes back short or the pass's cap is reached.
/// </summary>
public sealed partial class NotificationCleanupWorker(IBackgroundOperationRunner runner, TimeProvider time, ILogger<NotificationCleanupWorker> logger)
{
    public const string LeaseName = "notification-cleanup";

    // Well under the 5,000 locks at which SQL Server escalates a statement's row locks to a table lock.
    public const int BatchSize = 1000;

    public const int MaxBatchesPerPass = 50;

    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);

    public async Task<NotificationCleanupResult> RunAsync(JobLeaseTiming leaseTiming, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leaseTiming);

        var lease = new JobRunLease(runner, time, leaseTiming, LeaseName);
        var attempt = await lease.TryAcquireAsync(cancellationToken).ConfigureAwait(false);
        if (!attempt.Acquired)
        {
            LogLeaseHeldElsewhere(logger, attempt.HeldUntilUtc);
            return new NotificationCleanupResult(NotificationCleanupEnd.LeaseHeldElsewhere, 0);
        }

        var deleted = 0;
        try
        {
            for (var batch = 0; batch < MaxBatchesPerPass; batch++)
            {
                await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
                var batchDeleted = await runner.RunAsync<NotificationRetention, int>((retention, ct) => retention.DeleteBatchAsync(BatchSize, ct), cancellationToken).ConfigureAwait(false);
                deleted += batchDeleted;
                if (batchDeleted < BatchSize)
                {
                    break;
                }
            }

            LogCleaned(logger, deleted);
            return new NotificationCleanupResult(NotificationCleanupEnd.Ran, deleted);
        }
        catch (DomainException error) when (JobRunLease.IsLost(error))
        {
            LogLeaseLost(logger, lease.LostCause ?? error.Code, deleted);
            return new NotificationCleanupResult(NotificationCleanupEnd.LeaseLost, deleted);
        }
        finally
        {
            // Not the pass's token: a stopping host still releases, so another process needn't wait for the lease to expire.
            using var releaseTimeout = new CancellationTokenSource(ReleaseTimeout, time);
            await ReleaseAsync(lease, releaseTimeout.Token).ConfigureAwait(false);
        }
    }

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

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification cleanup deleted {Deleted} expired notifications.")]
    private static partial void LogCleaned(ILogger logger, int deleted);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification cleanup skipped: another process holds its job lease until {HeldUntilUtc}.")]
    private static partial void LogLeaseHeldElsewhere(ILogger logger, DateTimeOffset? heldUntilUtc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notification cleanup stopped after {Deleted} deletions: the job lease is no longer this pass's ({Cause}).")]
    private static partial void LogLeaseLost(ILogger logger, string cause, int deleted);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notification cleanup could not release its job lease: {ErrorType}; another process can run once it expires.")]
    private static partial void LogLeaseNotReleased(ILogger logger, string errorType);
}
