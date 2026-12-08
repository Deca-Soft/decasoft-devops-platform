using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <summary>Job-only: no page runs it. Deletes whole conversations idle longer than the retention (docs/23 §11, D3).</summary>
public sealed class TranscriptRetention(IConversationRepository conversations, TimeProvider time)
{
    /// <summary>Eligible conversations after <paramref name="afterConversationId"/>, in id order.</summary>
    public Task<IReadOnlyList<int>> ListEligibleAsync(int afterConversationId, int retentionDays, int maxCount, CancellationToken cancellationToken)
    {
        EnsureRetention(retentionDays);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        return conversations.ListRetentionCandidatesAsync(afterConversationId, time.GetUtcNow().AddDays(-retentionDays), maxCount, cancellationToken);
    }

    /// <returns>1 when the conversation was deleted, 0 when it was gone or no longer eligible.</returns>
    public Task<int> DeleteAsync(int conversationId, int retentionDays, CancellationToken cancellationToken)
    {
        EnsureRetention(retentionDays);
        return conversations.DeleteExpiredAsync(conversationId, retentionDays, time.GetUtcNow(), cancellationToken);
    }

    internal static void EnsureRetention(int retentionDays)
    {
        if (retentionDays is < Conversation.MinimumRetentionDays or > Conversation.MaximumRetentionDays)
        {
            throw Conversation.RetentionOutOfRangeError();
        }
    }
}
