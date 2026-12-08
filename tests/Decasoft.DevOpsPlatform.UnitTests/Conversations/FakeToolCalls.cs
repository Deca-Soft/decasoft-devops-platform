using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

/// <summary>Tool call rows in memory, as one conversation's; the fence holds while <see cref="LeaseHeld"/> is true.</summary>
internal sealed class FakeToolCalls : IAgentToolCallRepository
{
    public List<AgentToolCallStart> Starts { get; } = [];

    public List<AgentToolCallResult> Results { get; } = [];

    public List<(string ToolUseId, string Action, byte Attempt)> Audited { get; } = [];

    public (int Sequence, string ContentJson)? LatestAssistant { get; set; }

    public bool LeaseHeld { get; set; } = true;

    public int ToolCalls { get; private set; }

    public Task<TResult?> LatestAssistantMessageAsync<TResult>(int conversationId, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken) =>
        LatestAssistant is { } latest
            ? Task.FromResult<TResult?>(selector.Compile()(ConversationMessage.Record(Guid.NewGuid(), conversationId, latest.Sequence, MessageRole.Assistant, MessageOrigin.ModelResponse, latest.ContentJson, true, DateTimeOffset.UnixEpoch)))
            : Task.FromResult<TResult?>(default);

    public Task<bool> ToolResultsStoredAsync(int conversationId, int forAssistantSequence, CancellationToken cancellationToken) => Task.FromResult(false);

    public Task<TResult?> FindResultAsync<TResult>(int conversationId, string toolUseId, Expression<Func<AgentToolCallResult, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Results.Where(r => r.ToolUseId == toolUseId).Select(selector.Compile()).FirstOrDefault());

    public Task<IReadOnlyList<TResult>> ListResultsAsync<TResult>(
        int conversationId, IReadOnlyCollection<string> toolUseIds, Expression<Func<AgentToolCallResult, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Results.Where(r => toolUseIds.Contains(r.ToolUseId)).Select(selector.Compile())]);

    public Task<bool> StartExistsAsync(int conversationId, string toolUseId, CancellationToken cancellationToken) => Task.FromResult(Starts.Any(s => s.ToolUseId == toolUseId));

    public Task<bool> AuditedAsync(int conversationId, string toolUseId, string action, byte turnAttempt, CancellationToken cancellationToken) =>
        Task.FromResult(Audited.Contains((toolUseId, action, turnAttempt)));

    public void AddStart(AgentToolCallStart start) => Starts.Add(start);

    public void AddResult(AgentToolCallResult result) => Results.Add(result);

    public Task<bool> FenceAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, CancellationToken cancellationToken) => Task.FromResult(LeaseHeld);

    public Task<bool> CountToolCallAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, int maxToolCalls, CancellationToken cancellationToken)
    {
        if (!LeaseHeld || ToolCalls >= maxToolCalls)
        {
            return Task.FromResult(false);
        }

        ToolCalls++;
        return Task.FromResult(true);
    }
}
