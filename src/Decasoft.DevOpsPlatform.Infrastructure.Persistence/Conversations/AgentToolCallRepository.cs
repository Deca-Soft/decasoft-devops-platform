using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Conversations;

internal sealed class AgentToolCallRepository(PlatformDbContext db) : IAgentToolCallRepository
{
    public Task<TResult?> LatestAssistantMessageAsync<TResult>(int conversationId, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<ConversationMessage>()
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.Role == MessageRole.Assistant && m.InContext)
            .OrderByDescending(m => m.Sequence).ThenByDescending(m => m.Id)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<bool> ToolResultsStoredAsync(int conversationId, int forAssistantSequence, CancellationToken cancellationToken) =>
        db.Set<ConversationMessage>().AnyAsync(m => m.ConversationId == conversationId && m.ForAssistantSequence == forAssistantSequence, cancellationToken);

    public Task<TResult?> FindResultAsync<TResult>(int conversationId, string toolUseId, Expression<Func<AgentToolCallResult, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<AgentToolCallResult>().AsNoTracking().Where(r => r.ConversationId == conversationId && r.ToolUseId == toolUseId).Select(selector).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TResult>> ListResultsAsync<TResult>(
        int conversationId, IReadOnlyCollection<string> toolUseIds, Expression<Func<AgentToolCallResult, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<AgentToolCallResult>()
            .AsNoTracking()
            .Where(r => r.ConversationId == conversationId && toolUseIds.Contains(r.ToolUseId))
            .OrderBy(r => r.Id)
            .Take(MaxToolUsesPerMessage)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<bool> StartExistsAsync(int conversationId, string toolUseId, CancellationToken cancellationToken) =>
        db.Set<AgentToolCallStart>().AnyAsync(s => s.ConversationId == conversationId && s.ToolUseId == toolUseId, cancellationToken);

    public Task<bool> AuditedAsync(int conversationId, string toolUseId, string action, byte turnAttempt, CancellationToken cancellationToken) =>
        db.Set<AuditEntry>().AnyAsync(
            a => a.ConversationId == conversationId && a.ToolUseId == toolUseId && a.Action == action && a.AgentTurnAttempt == turnAttempt, cancellationToken);

    public void AddStart(AgentToolCallStart start) => db.Set<AgentToolCallStart>().Add(start);

    public void AddResult(AgentToolCallResult result) => db.Set<AgentToolCallResult>().Add(result);

    // Invariant 3's cap, not a bound the model's output keeps: only its size limits a message's tool_use blocks, and one with
    // more results than this never gets its ToolResults message.
    private const int MaxToolUsesPerMessage = 256;
}
