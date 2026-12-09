namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <summary>Which counters a call reserves on (docs/23 §10, §4.4 "Limits"): a review step on Global and its side and version's <c>RequestReview</c> counter, never on a person's User or Conversation counter.</summary>
public enum ModelCallScope
{
    Chat = 1,
    RequestReview = 2,
}

/// <param name="UserId">For a review step, the request's requester, whoever holds the step's ticket: attribution only, never a User counter to reserve on.</param>
public sealed record ModelCallBudgetRequest(int TurnId, int ConversationId, int UserId, int Sequence, byte Attempt, ModelCallScope Scope = ModelCallScope.Chat);

/// <param name="SystemNoticeCode">A notice the request carries, such as <c>near_budget</c> (docs/23 §6.1); null for none.</param>
public sealed record ModelCallBudget(int MaxTokens, string? SystemNoticeCode);

/// <summary>
/// What a model call may spend (docs/23 §10), asked by <c>reserve</c> and told by <c>complete</c> inside their transactions.
/// DOP-189 adds the implementation that reserves and settles on the usage ledger.
/// </summary>
public interface IModelCallBudget
{
    /// <exception cref="Domain.Common.DomainException"><see cref="Domain.Conversations.AgentErrors.LimitRefused"/> when the call doesn't fit.</exception>
    Task<ModelCallBudget> ReserveAsync(ModelCallBudgetRequest request, CancellationToken cancellationToken);

    /// <returns>The call's cost in micro-USD; null when nothing priced it, never 0 in its place (CLAUDE.md invariant 16).</returns>
    Task<long?> SettleAsync(ModelCallBudgetRequest request, string? usageJson, string? servedModel, CancellationToken cancellationToken);
}

/// <summary>
/// Until the usage ledger exists (DOP-189): a chat call gets <see cref="AgentLimits.MaxTokensPerCall"/>, a review step
/// <see cref="AgentLimits.ReviewMaxTokens"/>, and nothing is priced or counted, the Global review headroom included.
/// </summary>
public sealed class UnmeteredModelCallBudget(AgentLimits limits) : IModelCallBudget
{
    public Task<ModelCallBudget> ReserveAsync(ModelCallBudgetRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(new ModelCallBudget(request.Scope == ModelCallScope.RequestReview ? limits.ReviewMaxTokens : limits.MaxTokensPerCall, SystemNoticeCode: null));
    }

    public Task<long?> SettleAsync(ModelCallBudgetRequest request, string? usageJson, string? servedModel, CancellationToken cancellationToken) =>
        Task.FromResult<long?>(null);
}
