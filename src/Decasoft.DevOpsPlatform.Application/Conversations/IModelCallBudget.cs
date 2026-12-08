namespace Decasoft.DevOpsPlatform.Application.Conversations;

public sealed record ModelCallBudgetRequest(int TurnId, int ConversationId, int UserId, int Sequence, byte Attempt);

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

/// <summary>Until the usage ledger exists (DOP-189): every call gets <see cref="AgentLimits.MaxTokensPerCall"/>, and nothing is priced.</summary>
public sealed class UnmeteredModelCallBudget(AgentLimits limits) : IModelCallBudget
{
    public Task<ModelCallBudget> ReserveAsync(ModelCallBudgetRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new ModelCallBudget(limits.MaxTokensPerCall, SystemNoticeCode: null));

    public Task<long?> SettleAsync(ModelCallBudgetRequest request, string? usageJson, string? servedModel, CancellationToken cancellationToken) =>
        Task.FromResult<long?>(null);
}
