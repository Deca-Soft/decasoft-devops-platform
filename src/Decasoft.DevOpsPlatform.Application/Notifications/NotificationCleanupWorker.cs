using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Notifications;

public sealed record NotificationCleanupResult(LeasedPassEnd End, int Deleted);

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

    public async Task<NotificationCleanupResult> RunAsync(JobLeaseTiming leaseTiming, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leaseTiming);

        var deleted = 0;
        var end = await new LeasedJobPass(runner, time, logger).RunAsync(
            LeaseName,
            leaseTiming,
            async (lease, ct) =>
            {
                for (var batch = 0; batch < MaxBatchesPerPass; batch++)
                {
                    await lease.EnsureHeldAsync(ct).ConfigureAwait(false);
                    var batchDeleted = await runner.RunAsync<NotificationRetention, int>((retention, c) => retention.DeleteBatchAsync(BatchSize, c), ct).ConfigureAwait(false);
                    deleted += batchDeleted;
                    if (batchDeleted < BatchSize)
                    {
                        break;
                    }
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (end != LeasedPassEnd.LeaseHeldElsewhere)
        {
            LogCleaned(logger, deleted, end);
        }

        return new NotificationCleanupResult(end, deleted);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification cleanup deleted {Deleted} expired notifications ({End}).")]
    private static partial void LogCleaned(ILogger logger, int deleted, LeasedPassEnd end);
}
