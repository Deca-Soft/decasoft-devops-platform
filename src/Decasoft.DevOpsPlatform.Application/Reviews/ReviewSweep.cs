using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <summary>
/// One run of the review sweep (docs/23 §4.4 "Review sweep"): review turns past their deadline that no worker runs become
/// Interrupted, each with its step's outcome and the chain's next step, in one transaction. Job-only.
/// </summary>
public sealed class ReviewSweep(IReviewRepository reviews, IUnitOfWork unitOfWork, AgentTurnEnds ends, TimeProvider time)
{
    public const int MaxPerRun = 20;

    public Task<bool> IsDueAsync(CancellationToken cancellationToken) => reviews.AnyExpiredReviewAsync(time.GetUtcNow(), cancellationToken);

    /// <returns>The conversations whose review turn it ended.</returns>
    public async Task<IReadOnlyList<int>> RunAsync(CancellationToken cancellationToken)
    {
        var changed = new List<int>();
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                changed.Clear();
                foreach (var turn in await reviews.InterruptExpiredReviewsAsync(time.GetUtcNow(), MaxPerRun, ct).ConfigureAwait(false))
                {
                    changed.Add(turn.ConversationId);
                    await ends.EndedAsync(turn, ct).ConfigureAwait(false);
                }
            },
            cancellationToken).ConfigureAwait(false);
        return changed;
    }
}

/// <summary>Runs <see cref="ReviewSweep"/> under the <c>agent-review-sweep</c> lease, so one host sweeps at a time.</summary>
public sealed partial class ReviewSweepWorker(IBackgroundOperationRunner runner, TimeProvider time, ILogger<ReviewSweepWorker> logger)
{
    public const string LeaseName = "agent-review-sweep";

    /// <returns>The conversations whose review turn the pass ended; none when another host holds the lease.</returns>
    public async Task<IReadOnlyList<int>> RunAsync(JobLeaseTiming leaseTiming, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leaseTiming);
        IReadOnlyList<int> changed = [];

        // Taking the lease is a write every minute; an idle app has no step to sweep and skips it.
        if (!await runner.RunAsync<ReviewSweep, bool>((sweep, ct) => sweep.IsDueAsync(ct), cancellationToken).ConfigureAwait(false))
        {
            return changed;
        }

        await new LeasedJobPass(runner, time, logger).RunAsync(
            LeaseName,
            leaseTiming,
            async (lease, ct) =>
            {
                await lease.EnsureHeldAsync(ct).ConfigureAwait(false);
                changed = await runner.RunAsync<ReviewSweep, IReadOnlyList<int>>((sweep, c) => sweep.RunAsync(c), ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        if (changed.Count > 0)
        {
            LogSwept(logger, changed.Count);
        }

        return changed;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The review sweep ended {Count} review steps past their deadline.")]
    private static partial void LogSwept(ILogger logger, int count);
}
