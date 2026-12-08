using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

/// <summary>
/// A conversation's tool calls (docs/23 §4.1): their start and result rows and the assistant message that asked for them. The
/// turn's fence is <see cref="IAgentTurnRepository.FenceAsync"/>.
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
}
