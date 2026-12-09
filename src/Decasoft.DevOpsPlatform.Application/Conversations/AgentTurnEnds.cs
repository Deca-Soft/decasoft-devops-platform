using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <summary>A review step's end: its outcome and the chain's next step, written in the transaction that ends its turn.</summary>
public interface IReviewTurnEnds
{
    Task EndedAsync(int conversationId, EndedReviewTurn turn, CancellationToken cancellationToken);
}

/// <summary>
/// What the transaction that ends a turn also writes, whoever ends it: its pending tool calls closed, and for a review step its
/// outcome and the chain's next step (docs/23 §4.4, §6.2).
/// </summary>
public sealed class AgentTurnEnds(Tools.AgentToolResults toolResults, IReviewTurnEnds reviews)
{
    public async Task EndedAsync(EndedTurn turn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(turn);
        await toolResults.ClosePendingAsync(turn.ConversationId, turn.TurnId, cancellationToken).ConfigureAwait(false);
        if (turn.Review is { } review)
        {
            await reviews.EndedAsync(turn.ConversationId, review, cancellationToken).ConfigureAwait(false);
        }
    }
}
