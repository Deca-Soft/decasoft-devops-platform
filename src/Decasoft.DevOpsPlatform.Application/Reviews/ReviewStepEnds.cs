using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <summary>Who the chain's turns run for: the next step's turn carries the same roles and session (docs/23 §4.4 "Ticket").</summary>
public sealed record ReviewStepContext(int ChainId, int ConversationId, UserRoles SenderRoles, DateTimeOffset? SenderSessionIssuedAtUtc);

internal sealed record ChainStart(Guid CreationKey, ReviewSide Side, int ChangeRequestId, int RequestVersion, int StartedByUserId);

/// <summary>
/// Every end of a review step writes its <c>ReviewStepOutcomes</c> row in the transaction that ends its turn, then enqueues the
/// next step or ends the chain (docs/23 §4.4 "Every step ends with an outcome"). Runs inside the caller's transaction, and
/// returns at once for a step that already has its outcome, so a transaction run again after a lost commit writes nothing twice.
/// Each step's ledger entry is written before it and again with its outcome (docs/23 §7).
/// </summary>
public sealed class ReviewStepEnds(
    IReviewRepository reviews, IConversationRepository conversations, IAuditEntryRepository audit, ReviewStepInputs inputs, IUnitOfWork unitOfWork, AgentLimits limits, TimeProvider time)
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
            AgentTurnStatus.Failed when turn.ErrorCode == ReviewErrorCodes.InputTooLarge => new(turn.Step, ReviewStepOutcome.LimitReached, ReviewErrorCodes.InputTooLarge),
            AgentTurnStatus.Failed => new(turn.Step, ReviewStepOutcome.Failed, turn.ErrorCode ?? ReviewErrorCodes.OutputMissing),
            _ => new(turn.Step, ReviewStepOutcome.Failed, ReviewErrorCodes.OutputMissing),
        };
    }

    /// <summary>
    /// Step 0's entry before it runs and, for a chain started past a cap, the outcomes of the reviewers that will not run.
    /// Called by the chain start inside its transaction, before step 0's findings.
    /// </summary>
    public async Task BeginAsync(ReviewStepContext context, StepEnd? reviewersSkipped, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var chain = await ChainAsync(context, cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        await WriteEntryAsync(context, chain, new ReviewStepEntry(0, null, null, null, null, 0, 0), now, cancellationToken).ConfigureAwait(false);
        for (var step = 1; reviewersSkipped is not null && step <= ReviewChainRules.LastStep; step++)
        {
            await EndStepAsync(context, chain, reviewersSkipped with { Step = step }, null, 0, 0, findingCount: 0, now, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes the step's outcome, the outcomes of steps that will not run, and the next step's turn. A step whose input can't be
    /// built ends at once, and the chain goes on from it in the same transaction.
    /// </summary>
    public async Task RecordAsync(ReviewStepContext context, StepEnd end, string? promptVersion, int refusedFindingCount, int cutCount, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(end);
        var chain = await ChainAsync(context, cancellationToken).ConfigureAwait(false);
        var (pending, version, refused, cuts) = (end, promptVersion, refusedFindingCount, cutCount);
        while (true)
        {
            var outcomes = await reviews.ListOutcomesAsync(context.ChainId, cancellationToken).ConfigureAwait(false);
            if (outcomes.Any(o => o.Step == pending.Step))
            {
                return;
            }

            var now = time.GetUtcNow();
            var findings = await reviews.ListFindingsAsync(context.ChainId, cancellationToken).ConfigureAwait(false);
            var findingCount = findings.Count(f => f.Step == pending.Step);
            await EndStepAsync(context, chain, pending, version, refused, cuts, findingCount, now, cancellationToken).ConfigureAwait(false);
            var next = ReviewChainRules.After(pending, findings);
            foreach (var skipped in next.AlsoEnded.Where(s => outcomes.All(o => o.Step != s.Step)))
            {
                await EndStepAsync(context, chain, skipped, null, 0, 0, findingCount: 0, now, cancellationToken).ConfigureAwait(false);
            }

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

    private async Task<ChainStart> ChainAsync(ReviewStepContext context, CancellationToken cancellationToken) =>
        await reviews.GetChainAsync(context.ChainId, c => new ChainStart(c.CreationKey, c.Side, c.ChangeRequestId, c.RequestVersion, c.StartedByUserId), cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("A review step's chain is never deleted while its turn exists.");

    private async Task EndStepAsync(
        ReviewStepContext context, ChainStart chain, StepEnd end, string? promptVersion, int refused, int cuts, int findingCount, DateTimeOffset now, CancellationToken cancellationToken)
    {
        reviews.AddOutcome(ReviewStepOutcomeRecord.Record(context.ChainId, end, promptVersion, refused, cuts, now));
        await WriteEntryAsync(context, chain, new ReviewStepEntry(end.Step, null, null, promptVersion, end, findingCount, refused), now, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteEntryAsync(ReviewStepContext context, ChainStart chain, ReviewStepEntry entry, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var purpose = string.Create(CultureInfo.InvariantCulture, $"audit/review/{entry.Step}/{(entry.End is null ? "start" : "end")}");
        audit.Add(AgentAuditEntries.ReviewStep(
            AgentMessageGate.DerivedKey(chain.CreationKey, purpose),
            chain.StartedByUserId,
            chain.Side,
            new SubmitCheckSubject(chain.ChangeRequestId, chain.RequestVersion, context.ChainId),
            context.ConversationId,
            entry,
            now));

        // The ledger is append-only: EF would send two of its rows in one save as a MERGE, which SQL Server refuses there.
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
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
        var inputSha256 = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        reviews.AddStepStart(ReviewStepStart.Record(context.ChainId, role, turn.Id, inputSha256, now));
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        await WriteEntryAsync(context, chain, new ReviewStepEntry(step, turn.Id, inputSha256, null, null, 0, 0), now, cancellationToken).ConfigureAwait(false);
        return null;
    }
}
