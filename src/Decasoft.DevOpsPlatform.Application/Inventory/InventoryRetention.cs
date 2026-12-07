using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

public sealed record InventoryRetentionResult(int ScansDeleted, int RunsDeleted);

/// <summary>DELETE only, never TRUNCATE or RESEED: scan ids must keep going up.</summary>
public sealed class InventoryRetention(IInventoryScanRepository scans, IInventoryRunRepository runs, TimeProvider time)
{
    // Well under the 5,000 locks at which SQL Server escalates a statement's row locks to a table lock.
    public const int BatchSize = 1000;

    public const int MaxBatchesPerPass = 20;

    public static readonly TimeSpan MinimumKeep = TimeSpan.FromDays(1);

    // Without a cap, a retention of about 2,025 years puts the cutoff before year 1 and every pass throws.
    public static readonly TimeSpan MaximumKeep = TimeSpan.FromDays(3650);

    public async Task<InventoryRetentionResult> DeleteExpiredAsync(TimeSpan keep, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(keep, MinimumKeep);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(keep, MaximumKeep);

        var cutoff = time.GetUtcNow() - keep;
        var latestFinishedRunId = await runs.GetLatestFinishedAsync(r => (int?)r.Id, cancellationToken).ConfigureAwait(false);

        var scansDeleted = await DeleteInBatchesAsync(
            (maxCount, ct) => scans.DeleteExpiredAsync(cutoff, latestFinishedRunId, maxCount, ct), cancellationToken).ConfigureAwait(false);
        var runsDeleted = latestFinishedRunId is { } runId
            ? await DeleteInBatchesAsync((maxCount, ct) => runs.DeleteExpiredAsync(cutoff, runId, maxCount, ct), cancellationToken).ConfigureAwait(false)
            : 0;
        return new InventoryRetentionResult(scansDeleted, runsDeleted);
    }

    private static async Task<int> DeleteInBatchesAsync(Func<int, CancellationToken, Task<int>> deleteBatch, CancellationToken cancellationToken)
    {
        var total = 0;
        for (var batch = 0; batch < MaxBatchesPerPass; batch++)
        {
            var deleted = await deleteBatch(BatchSize, cancellationToken).ConfigureAwait(false);
            total += deleted;
            // A batch whose answer was lost runs again, finds nothing and reports 0: this pass ends early, the next goes on.
            if (deleted < BatchSize)
            {
                break;
            }
        }

        return total;
    }
}
