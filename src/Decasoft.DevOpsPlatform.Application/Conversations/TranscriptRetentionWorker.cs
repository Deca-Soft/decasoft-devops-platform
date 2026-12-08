using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

public sealed record TranscriptRetentionResult(LeasedPassEnd End, int Deleted);

/// <summary>
/// One pass of the transcript retention under its own job lease (docs/23 §11): keyset by conversation id, it tries at most
/// <see cref="Conversation.RetentionRunMaxCount"/> eligible conversations and deletes each in its own scope and transaction.
/// </summary>
public sealed partial class TranscriptRetentionWorker(IBackgroundOperationRunner runner, TimeProvider time, ILogger<TranscriptRetentionWorker> logger)
{
    public const string LeaseName = "agent-transcript-retention";

    public const int PageSize = 50;

    public async Task<TranscriptRetentionResult> RunAsync(int retentionDays, JobLeaseTiming leaseTiming, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leaseTiming);
        TranscriptRetention.EnsureRetention(retentionDays);

        var deleted = 0;
        var end = await new LeasedJobPass(runner, time, logger).RunAsync(
            LeaseName,
            leaseTiming,
            async (lease, ct) =>
            {
                var afterConversationId = 0;
                var tried = 0;
                while (tried < Conversation.RetentionRunMaxCount)
                {
                    var asked = Math.Min(PageSize, Conversation.RetentionRunMaxCount - tried);
                    var page = await runner.RunAsync<TranscriptRetention, IReadOnlyList<int>>(
                        (retention, c) => retention.ListEligibleAsync(afterConversationId, retentionDays, asked, c), ct).ConfigureAwait(false);
                    foreach (var conversationId in page)
                    {
                        await lease.EnsureHeldAsync(ct).ConfigureAwait(false);
                        deleted += await runner.RunAsync<TranscriptRetention, int>((retention, c) => retention.DeleteAsync(conversationId, retentionDays, c), ct).ConfigureAwait(false);
                        afterConversationId = conversationId;
                        tried++;
                    }

                    if (page.Count < asked)
                    {
                        break;
                    }
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (end != LeasedPassEnd.LeaseHeldElsewhere)
        {
            LogRan(logger, deleted, end);
        }

        return new TranscriptRetentionResult(end, deleted);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Transcript retention deleted {Deleted} conversations ({End}).")]
    private static partial void LogRan(ILogger logger, int deleted, LeasedPassEnd end);
}
