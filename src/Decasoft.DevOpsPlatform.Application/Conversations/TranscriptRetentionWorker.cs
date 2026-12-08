using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

public sealed record TranscriptRetentionResult(LeasedPassEnd End, int Deleted);

/// <summary>
/// One pass of the transcript retention under its own job lease (docs/23 §11): keyset by conversation id, it pages past every
/// eligible conversation, failed ones included, trying at most <see cref="MaxAttemptsPerPass"/>, and deletes each in its own
/// scope and transaction.
/// </summary>
public sealed partial class TranscriptRetentionWorker(IBackgroundOperationRunner runner, TimeProvider time, ILogger<TranscriptRetentionWorker> logger)
{
    public const string LeaseName = "agent-transcript-retention";

    public const int PageSize = 50;

    // An attempt cap, not a time limit: it bounds a pass's database calls however slow the database is, and only this many
    // refused deletes in one pass (each logged as an error) could keep a later conversation from being tried.
    public const int MaxAttemptsPerPass = 10_000;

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
                while (true)
                {
                    if (tried == MaxAttemptsPerPass)
                    {
                        LogStoppedAtCap(logger, MaxAttemptsPerPass);
                        break;
                    }

                    var asked = Math.Min(PageSize, MaxAttemptsPerPass - tried);
                    var page = await runner.RunAsync<TranscriptRetention, IReadOnlyList<int>>(
                        (retention, c) => retention.ListEligibleAsync(afterConversationId, retentionDays, asked, c), ct).ConfigureAwait(false);
                    foreach (var conversationId in page)
                    {
                        await lease.EnsureHeldAsync(ct).ConfigureAwait(false);
                        deleted += await TryDeleteAsync(conversationId, retentionDays, ct).ConfigureAwait(false);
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

    // A conversation the database refuses to delete must not stop the others behind it.
    private async Task<int> TryDeleteAsync(int conversationId, int retentionDays, CancellationToken cancellationToken)
    {
        try
        {
            return await runner.RunAsync<TranscriptRetention, int>((retention, c) => retention.DeleteAsync(conversationId, retentionDays, c), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !JobRunLease.IsLost(error))
        {
            LogDeleteFailed(logger, conversationId, error is DomainException { Code: var code } ? code : ConversationErrorCodes.RetentionDeleteFailed, error.GetType().Name);
            return 0;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Transcript retention deleted {Deleted} conversations ({End}).")]
    private static partial void LogRan(ILogger logger, int deleted, LeasedPassEnd end);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Transcript retention stopped at its cap of {MaxAttempts} attempts; the next pass starts again from the lowest id.")]
    private static partial void LogStoppedAtCap(ILogger logger, int maxAttempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Transcript retention could not delete conversation {ConversationId}: {Code} ({ErrorType}); the run goes on.")]
    private static partial void LogDeleteFailed(ILogger logger, int conversationId, string code, string errorType);
}
