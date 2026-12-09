using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <param name="Messages">The in-context messages stored after the caller's last sequence, in order: at most <see cref="ConversationMessage.ReadMaxCount"/>.</param>
/// <param name="MoreMessages">Whether more of them exist after the last one returned.</param>
public sealed record ModelCallReserved(int MaxTokens, string? SystemNoticeCode, IReadOnlyList<ConversationMessageDto> Messages, bool MoreMessages);

internal sealed record TurnCallState(
    AgentTurnStatus Status, Guid? LeaseOwner, DateTimeOffset? LeaseExpiresAtUtc, DateTimeOffset DeadlineUtc, int ModelCalls, int ConversationId, Guid CreationKey, AgentTurnKind Kind);

/// <summary>
/// <c>reserve</c> (docs/23 §6.2 step 3, §10): renews the lease and counts the model call in one conditional UPDATE, asks the
/// budget, and returns what was stored since the caller's last message. Job-only: the caller is the Agents host.
/// </summary>
public sealed class AgentModelCallReserve(IAgentTurnRepository turns, IReviewRepository reviews, IUnitOfWork unitOfWork, IModelCallBudget budget, AgentMessageGate gate, AgentLimits limits, TimeProvider time)
{
    /// <exception cref="DomainException">
    /// <see cref="AgentErrors.LeaseLost"/>, <see cref="AgentErrors.LeaseExpired"/>, <see cref="AgentErrors.TurnTimedOut"/>, or
    /// <see cref="AgentErrors.LimitRefused"/> past the model calls of a message or when the budget refuses.
    /// </exception>
    public async Task<ModelCallReserved> ReserveAsync(AgentTicket ticket, int sequence, byte attempt, int afterSequence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (sequence < 1 || attempt < 1 || afterSequence < 0)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A model call needs a sequence and an attempt from 1.");
        }

        ModelCallBudget? granted = null;
        TurnCallState? overLimit = null;
        var review = false;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                granted = null;
                overLimit = null;
                var now = time.GetUtcNow();
                var state = await StateAsync(ticket, ct).ConfigureAwait(false);
                Demand(state, ticket, now);
                review = state.Kind == AgentTurnKind.Review;
                if (sequence > state.ModelCalls && sequence > limits.MaxModelCallsPerMessage)
                {
                    overLimit = state;
                    return;
                }

                var scope = review ? ModelCallScope.RequestReview : ModelCallScope.Chat;
                var attributed = review ? await reviews.FindReviewRequesterAsync(ticket.TurnId, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("A review turn always has a chain.") : ticket.UserId;
                granted = await budget.ReserveAsync(new ModelCallBudgetRequest(ticket.TurnId, ticket.ConversationId, attributed, sequence, attempt, scope), ct).ConfigureAwait(false);
                if (!await turns.RenewForModelCallAsync(ticket.TurnId, ticket.LeaseOwner, now, now + limits.LeaseDuration, sequence, limits.MaxModelCallsPerMessage, ct).ConfigureAwait(false))
                {
                    // The row changed since the read: say why from what it holds now.
                    Demand(await StateAsync(ticket, ct).ConfigureAwait(false), ticket, now);
                    throw AgentErrors.LeaseLostError();
                }
            },
            cancellationToken).ConfigureAwait(false);
        if (overLimit is not null)
        {
            await gate.RefuseOverLimitAsync(AgentMessageGate.DerivedKey(overLimit.CreationKey, $"reserve/{sequence}"), ticket.ConversationId, AgentErrors.ModelCallsLimit, cancellationToken)
                .ConfigureAwait(false);
        }

        var reserved = granted ?? throw new InvalidOperationException("The unit of work returned without running the operation.");
        if (review)
        {
            // A reviewer reads only the input its claim built, never the chat (docs/23 §4.4 "Fresh context, no tools").
            return new ModelCallReserved(reserved.MaxTokens, reserved.SystemNoticeCode, [], MoreMessages: false);
        }

        var messages = await turns.ListContextAfterAsync(ticket.ConversationId, afterSequence, ConversationMessage.ReadMaxCount + 1, ConversationProjections.Message, cancellationToken)
            .ConfigureAwait(false);
        var more = messages.Count > ConversationMessage.ReadMaxCount;
        return new ModelCallReserved(reserved.MaxTokens, reserved.SystemNoticeCode, [.. more ? messages.Take(ConversationMessage.ReadMaxCount) : messages], more);
    }

    private async Task<TurnCallState> StateAsync(AgentTicket ticket, CancellationToken cancellationToken) =>
        await turns.GetAsync(
            ticket.TurnId,
            t => new TurnCallState(t.Status, t.LeaseOwner, t.LeaseExpiresAtUtc, t.DeadlineUtc, t.ModelCalls, t.ConversationId, t.CreationKey, t.Kind),
            cancellationToken).ConfigureAwait(false) ?? throw AgentErrors.LeaseLostError();

    private static void Demand(TurnCallState state, AgentTicket ticket, DateTimeOffset now)
    {
        if (state.Status != AgentTurnStatus.Running || state.LeaseOwner != ticket.LeaseOwner || state.ConversationId != ticket.ConversationId)
        {
            throw AgentErrors.LeaseLostError();
        }

        if (state.LeaseExpiresAtUtc is not { } expires || expires <= now)
        {
            throw AgentErrors.LeaseExpiredError();
        }

        if (state.DeadlineUtc <= now)
        {
            throw AgentErrors.TurnTimedOutError();
        }
    }
}
