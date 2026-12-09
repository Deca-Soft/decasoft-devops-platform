using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

/// <summary>A conversation tracked for a Send, with the facts its rules need, read in one query.</summary>
/// <param name="UserMessages">The messages the person typed; notices and tool results don't count.</param>
/// <param name="ReviewActive">Whether the active turn is a step of the draft's submit check, which refuses Send with its own message.</param>
public sealed record ConversationForSend(Conversation Conversation, int UserMessages, int LastSequence, bool AnswerActive, bool ReviewActive = false);

/// <summary>What a Send's keys already stored: its message, in a conversation, and its turn.</summary>
public sealed record SendKeyUse(Guid ConversationPublicId, int OwnerUserId, MessageOrigin Origin, int? TurnId);

public interface IConversationRepository
{
    void Add(Conversation conversation);

    void AddMessage(ConversationMessage message);

    void AddTurn(AgentTurn turn);

    Task<Conversation?> GetForUpdateAsync(int conversationId, CancellationToken cancellationToken);

    /// <returns>Null for a conversation that doesn't exist and for one <paramref name="ownerUserId"/> doesn't own alike.</returns>
    Task<ConversationForSend?> GetOwnedForSendAsync(Guid publicId, int ownerUserId, CancellationToken cancellationToken);

    /// <returns>Null when no message has <paramref name="messageKey"/>; the turn only when it has <paramref name="turnKey"/>.</returns>
    Task<SendKeyUse?> FindSendAsync(Guid messageKey, Guid turnKey, CancellationToken cancellationToken);

    Task<bool> HasActiveTurnAsync(Guid publicId, CancellationToken cancellationToken);

    /// <returns>The conversation's newest turn, by id; null before its first.</returns>
    Task<TResult?> GetLatestTurnAsync<TResult>(int conversationId, Expression<Func<AgentTurn, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// Whether <paramref name="promptVersion"/> last claimed before <paramref name="idleSinceUtc"/>, or never, while another
    /// version of its role claimed since then (docs/23 §6.2 step 6).
    /// </summary>
    Task<bool> IsPromptVersionRetiredAsync(string promptVersion, DateTimeOffset idleSinceUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Stop: one conditional UPDATE of a Queued or Running turn of the conversation not yet asked to stop. A Queued turn no worker
    /// holds ends as Cancelled at once; a Running one is flagged, and its worker stops at its next heartbeat, reserve or tool call.
    /// </summary>
    /// <returns>1 when it asked the turn to stop; 0 when the turn had finished, was asked already or isn't the conversation's.</returns>
    Task<int> RequestStopAsync(int turnId, int conversationId, CancellationToken cancellationToken);

    /// <returns>Null for a conversation that doesn't exist and for one <paramref name="ownerUserId"/> doesn't own alike.</returns>
    Task<TResult?> GetOwnedAsync<TResult>(Guid publicId, int ownerUserId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken);

    /// <returns>Null for a conversation that doesn't exist and for one <paramref name="ownerUserId"/> doesn't own alike.</returns>
    Task<TResult?> GetOwnedByIdAsync<TResult>(int conversationId, int ownerUserId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken);

    /// <returns>The public id of the owner's newest open conversation bound to the request, or null ("Create v2 with the assistant").</returns>
    Task<Guid?> FindOpenForRequestAsync(int ownerUserId, int changeRequestId, CancellationToken cancellationToken);

    /// <summary>The conversations of any status bound to the request, newest first, at most <see cref="Conversation.BoundToRequestMaxCount"/>.</summary>
    Task<IReadOnlyList<TResult>> ListBoundToRequestAsync<TResult>(int changeRequestId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken);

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

    /// <returns>1 when it deleted the conversation; 0 when, once the procedure held its row, it was gone or no longer eligible.</returns>
    Task<int> DeleteExpiredAsync(int conversationId, int retentionDays, DateTimeOffset nowUtc, CancellationToken cancellationToken);
}
