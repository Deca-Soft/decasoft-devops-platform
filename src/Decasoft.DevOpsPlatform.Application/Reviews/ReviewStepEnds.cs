using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <summary>Who the chain's turns run for: the next step's turn carries the same roles and session (docs/23 §4.4 "Ticket").</summary>
public sealed record ReviewStepContext(int ChainId, int ConversationId, UserRoles SenderRoles, DateTimeOffset? SenderSessionIssuedAtUtc);

internal sealed record ChainStart(Guid CreationKey, ReviewSide Side);

/// <summary>
/// Every end of a review step writes its <c>ReviewStepOutcomes</c> row in the transaction that ends its turn, then enqueues the
/// next step or ends the chain (docs/23 §4.4 "Every step ends with an outcome"). Runs inside the caller's transaction, and
/// returns at once for a step that already has its outcome, so a transaction run again after a lost commit writes nothing twice.
/// </summary>
public sealed class ReviewStepEnds(IReviewRepository reviews, IConversationRepository conversations, ReviewStepInputs inputs, IUnitOfWork unitOfWork, AgentLimits limits, TimeProvider time)
    : IReviewTurnEnds
{
    /// <summary>A review turn that ended without <c>complete</c> storing its output.</summary>
    public async Task EndedAsync(int conversationId, EndedReviewTurn turn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(turn);
        var context = new ReviewStepContext(turn.ChainId, conversationId, turn.SenderRoles, turn.SenderSessionIssuedAtUtc);
        await RecordAsync(context, OutcomeOf(turn), turn.PromptVersion, refusedFindingCount: 0, cutCount: 0, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The step's outcome as the approver reads it, from how its turn ended.</summary>
    public static StepEnd OutcomeOf(EndedReviewTurn turn)
    {
        ArgumentNullException.ThrowIfNull(turn);
        return turn.Status switch
        {
            AgentTurnStatus.Interrupted or AgentTurnStatus.Cancelled or AgentTurnStatus.Queued or AgentTurnStatus.Running => new(turn.Step, ReviewStepOutcome.NotFinished, AgentErrors.TurnInterrupted),
            AgentTurnStatus.TimedOut => new(turn.Step, ReviewStepOutcome.Failed, AgentErrors.TurnTimedOut),
            AgentTurnStatus.Refused => new(turn.Step, ReviewStepOutcome.Failed, AgentErrors.ModelRefused),
            AgentTurnStatus.LimitReached => new(turn.Step, ReviewStepOutcome.LimitReached, AgentErrors.LimitRefused),
            AgentTurnStatus.Failed when turn.ErrorCode == AgentErrors.LimitRefused => new(turn.Step, ReviewStepOutcome.LimitReached, AgentErrors.LimitRefused),
            AgentTurnStatus.Failed => new(turn.Step, ReviewStepOutcome.Failed, turn.ErrorCode ?? ReviewErrorCodes.OutputMissing),
            _ => new(turn.Step, ReviewStepOutcome.Failed, ReviewErrorCodes.OutputMissing),
        };
    }

    /// <summary>
    /// Writes the step's outcome, the outcomes of steps that will not run, and the next step's turn. A step whose input can't be
    /// built ends at once, and the chain goes on from it in the same transaction.
    /// </summary>
    public async Task RecordAsync(ReviewStepContext context, StepEnd end, string? promptVersion, int refusedFindingCount, int cutCount, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(end);
        var chain = await reviews.GetChainAsync(context.ChainId, c => new ChainStart(c.CreationKey, c.Side), cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("A review step's chain is never deleted while its turn exists.");
        var (pending, version, refused, cuts) = (end, promptVersion, refusedFindingCount, cutCount);
        while (true)
        {
            var outcomes = await reviews.ListOutcomesAsync(context.ChainId, cancellationToken).ConfigureAwait(false);
            if (outcomes.Any(o => o.Step == pending.Step))
            {
                return;
            }

            var now = time.GetUtcNow();
            reviews.AddOutcome(ReviewStepOutcomeRecord.Record(context.ChainId, pending, version, refused, cuts, now));
            var next = ReviewChainRules.After(pending, await reviews.ListFindingsAsync(context.ChainId, cancellationToken).ConfigureAwait(false));
            foreach (var skipped in next.AlsoEnded.Where(s => outcomes.All(o => o.Step != s.Step)))
            {
                reviews.AddOutcome(ReviewStepOutcomeRecord.Record(context.ChainId, skipped, promptVersion: null, 0, 0, now));
            }

            await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);

            // A chain started past a cap has its reviewers' outcomes before step 0's: nothing is queued for them.
            if (next.NextStep is not { } step || outcomes.Any(o => o.Step == step))
            {
                return;
            }

            if (await EnqueueAsync(context, chain, step, cancellationToken).ConfigureAwait(false) is not { } notRun)
            {
                return;
            }

            (pending, version, refused, cuts) = notRun;
        }
    }

    private async Task<(StepEnd End, string? PromptVersion, int Refused, int Cuts)?> EnqueueAsync(ReviewStepContext context, ChainStart chain, int step, CancellationToken cancellationToken)
    {
        var role = ReviewerRoles.For(chain.Side, step);
        var built = await inputs.BuildAsync(context.ChainId, role, cancellationToken).ConfigureAwait(false);
        if (built is null)
        {
            return (new StepEnd(step, ReviewStepOutcome.Failed, ReviewErrorCodes.VersionUnreadable), null, 0, 0);
        }

        if (built.Input.Json is not { } json)
        {
            return (new StepEnd(step, ReviewStepOutcome.LimitReached, ReviewErrorCodes.InputTooLarge), null, 0, built.Input.CutCount);
        }

        var now = time.GetUtcNow();
        var turn = AgentTurn.QueueReview(
            AgentMessageGate.DerivedKey(chain.CreationKey, string.Create(CultureInfo.InvariantCulture, $"review/{step}")),
            context.ConversationId,
            context.ChainId,
            step,
            role.ToString(),
            now + limits.ReviewStepDeadline,
            now,
            context.SenderRoles,
            context.SenderSessionIssuedAtUtc);
        conversations.AddTurn(turn);
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        reviews.AddStepStart(ReviewStepStart.Record(context.ChainId, role, turn.Id, SHA256.HashData(Encoding.UTF8.GetBytes(json)), now));
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }
}
