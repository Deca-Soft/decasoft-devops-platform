using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Hosts.Web.Jobs;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Conversations;

/// <summary>Every 60 s, so a review chain finishes even when no Agents host claims its steps (docs/23 §4.4 "Review sweep").</summary>
internal sealed class ReviewSweepJob(
    ReviewSweepWorker worker,
    AgentConversationNotifier notifier,
    TimeProvider time,
    ILogger<ReviewSweepJob> logger) : PeriodicJob(time, logger)
{
    // One transaction of at most 20 conditional UPDATEs and their outcomes, far inside half the lease.
    private static readonly JobLeaseTiming LeaseTiming = new(TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(30));

    protected override string JobName => ReviewSweepWorker.LeaseName;

    protected override TimeSpan Interval => TimeSpan.FromSeconds(60);

    protected override async Task RunPassAsync(CancellationToken stoppingToken)
    {
        foreach (var conversationId in await worker.RunAsync(LeaseTiming, stoppingToken).ConfigureAwait(false))
        {
            notifier.Publish(conversationId);
        }
    }
}
