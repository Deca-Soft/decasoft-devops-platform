using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

/// <summary>
/// A conversation's tool calls (docs/23 §4.1): their start and result rows, the assistant message that asked for them, and
/// the turn's fence. Every write but the fence's UPDATE runs inside the caller's operation.
/// </summary>
public interface IAgentToolCallRepository
{
    /// <summary>The conversation's latest in-context assistant message.</summary>
    Task<TResult?> LatestAssistantMessageAsync<TResult>(int conversationId, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>Whether the <see cref="MessageOrigin.ToolResults"/> message answering <paramref name="forAssistantSequence"/> is stored.</summary>
    Task<bool> ToolResultsStoredAsync(int conversationId, int forAssistantSequence, CancellationToken cancellationToken);

    Task<TResult?> FindResultAsync<TResult>(int conversationId, string toolUseId, Expression<Func<AgentToolCallResult, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>The results among <paramref name="toolUseIds"/>, in insert order.</summary>
    Task<IReadOnlyList<TResult>> ListResultsAsync<TResult>(
        int conversationId, IReadOnlyCollection<string> toolUseIds, Expression<Func<AgentToolCallResult, TResult>> selector, CancellationToken cancellationToken);

    Task<bool> StartExistsAsync(int conversationId, string toolUseId, CancellationToken cancellationToken);

    /// <summary>Whether the ledger holds <paramref name="action"/> for this tool call and turn attempt: its natural key (docs/23 §7).</summary>
    Task<bool> AuditedAsync(int conversationId, string toolUseId, string action, byte turnAttempt, CancellationToken cancellationToken);

    void AddStart(AgentToolCallStart start);

    void AddResult(AgentToolCallResult result);

    /// <summary>
    /// Step 10's fence (docs/23 §4.1): raises the Version of a Running turn whose still valid lease <paramref name="leaseOwner"/>
    /// holds, taking its row for the rest of the transaction.
    /// </summary>
    /// <returns>False when the turn ended, another worker holds it or the lease expired; nothing changed.</returns>
    Task<bool> FenceAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>As <see cref="FenceAsync"/>, and counts one tool call of the message while fewer than <paramref name="maxToolCalls"/> were.</summary>
    Task<bool> CountToolCallAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, int maxToolCalls, CancellationToken cancellationToken);
}
