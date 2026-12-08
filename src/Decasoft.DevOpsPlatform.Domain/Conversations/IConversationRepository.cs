using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

public interface IConversationRepository
{
    /// <returns>Null for a conversation that doesn't exist and for one <paramref name="ownerUserId"/> doesn't own alike.</returns>
    Task<TResult?> GetOwnedAsync<TResult>(Guid publicId, int ownerUserId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>The content length of the owner's messages after <paramref name="afterSequence"/>, in sequence order, at most <paramref name="maxCount"/>.</summary>
    Task<IReadOnlyList<MessageLength>> ListOwnedMessageLengthsAsync(int conversationId, int ownerUserId, int afterSequence, int maxCount, CancellationToken cancellationToken);

    /// <summary>
    /// The owner's messages after <paramref name="afterSequence"/> up to <paramref name="throughSequence"/>, in sequence order,
    /// at most <paramref name="maxCount"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListOwnedMessagesAsync<TResult>(
        int conversationId, int ownerUserId, int afterSequence, int throughSequence, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// Ids above <paramref name="afterConversationId"/>, in order, of conversations idle since before <paramref name="lastActivityBeforeUtc"/>
    /// with no Queued or Running turn and no submitted draft request. Candidates only: the deletion checks every rule again.
    /// </summary>
    Task<IReadOnlyList<int>> ListRetentionCandidatesAsync(int afterConversationId, DateTimeOffset lastActivityBeforeUtc, int maxCount, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the whole conversation in one transaction through the retention procedure, if it is still eligible when the
    /// procedure holds its row.
    /// </summary>
    /// <returns>1 when it deleted the conversation, 0 when it was no longer there or no longer eligible.</returns>
    Task<int> DeleteExpiredAsync(int conversationId, int retentionDays, DateTimeOffset nowUtc, CancellationToken cancellationToken);
}
