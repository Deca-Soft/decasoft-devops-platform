using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

internal sealed record ReviewTurnFacts(AgentTurnKind Kind, int? ChainId, byte? Step, string? ReviewerRole);

/// <summary>
/// <c>complete</c> for a review step (docs/23 §4.4): one transaction under the turn's fence ends the turn, records the model call,
/// validates the output against the version its input was built from, stores the findings and writes the step's outcome, which
/// enqueues the next step. It never writes a conversation message. The same call completed again answers as the first.
/// </summary>
public sealed class ReviewStepComplete(
    IAgentTurnRepository turns, IReviewRepository reviews, ReviewStepInputs inputs, ReviewStepEnds ends, IUnitOfWork unitOfWork, IModelCallBudget budget, TimeProvider time)
{
    /// <summary>The longest output read; a longer one fails the schema.</summary>
    public const int MaxOutputLength = 65_536;

    /// <returns>Null when the ticket's turn is a chat turn: <see cref="AgentModelCallComplete"/> stores it.</returns>
    /// <exception cref="DomainException"><see cref="AgentErrors.LeaseLost"/> once the turn ended or another worker holds it.</exception>
    public async Task<ModelCallCompleted?> CompleteIfReviewAsync(AgentTicket ticket, int sequence, byte attempt, CompleteModelCall command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(command);
        if (sequence < 1 || attempt < 1)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A model call needs a sequence and an attempt from 1.");
        }

        var facts = await turns.GetAsync(ticket.TurnId, t => new ReviewTurnFacts(t.Kind, t.ChainId, t.Step, t.ReviewerRole), cancellationToken).ConfigureAwait(false)
            ?? throw AgentErrors.LeaseLostError();
        if (facts.Kind != AgentTurnKind.Review)
        {
            return null;
        }

        if (facts.ChainId is not { } chainId || facts.Step is not { } stepNumber || !Enum.TryParse<ReviewerRole>(facts.ReviewerRole, ignoreCase: false, out var role))
        {
            throw new InvalidOperationException("A review turn always has its chain, step and reviewer.");
        }

        if (command.Role != "assistant" || command.StopReason?.Length > AgentModelCall.StopReasonMaxLength || command.ServedModel?.Length > AgentModelCall.ModelMaxLength
            || command.Usage?.GetRawText().Length > AgentModelCall.UsageMaxLength)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A review's output is an assistant's, with its usage, stop reason and model in their limits.");
        }

        var output = command.Content.ValueKind == JsonValueKind.Object && command.Content.GetRawText() is { Length: <= MaxOutputLength } raw ? raw : null;
        var step = new ReviewTurnStep(chainId, stepNumber, role);
        for (var round = 1; ; round++)
        {
            try
            {
                return await CompleteOnceAsync(ticket, sequence, attempt, command, output, step, cancellationToken).ConfigureAwait(false);
            }
            catch (DomainException error) when (error.Code is PersistenceErrorCodes.ConcurrencyConflict or PersistenceErrorCodes.DuplicateKey && round < AgentTurnFinish.MaxAttempts)
            {
                // A renewal raised the turn's version, or a repeat of this call committed first: read again.
            }
        }
    }

    private async Task<ModelCallCompleted> CompleteOnceAsync(
        AgentTicket ticket, int sequence, byte attempt, CompleteModelCall command, string? output, ReviewTurnStep step, CancellationToken cancellationToken)
    {
        ModelCallCompleted? completed = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                completed = null;

                // The model call, the turn's end and the step's outcome commit together: a recorded call is a step already ended.
                if (await turns.FindModelCallAsync(ticket.TurnId, sequence, attempt, c => c.Id, ct).ConfigureAwait(false) != 0)
                {
                    completed = await StoredAsync(step, ct).ConfigureAwait(false);
                    return;
                }

                var turn = await turns.GetForUpdateAsync(ticket.TurnId, ct).ConfigureAwait(false);
                if (turn is null || turn.ConversationId != ticket.ConversationId)
                {
                    throw AgentErrors.LeaseLostError();
                }

                var built = await inputs.BuildAsync(step.ChainId, step.Role, ct).ConfigureAwait(false);
                var check = built is null ? null : output is null ? null : ReviewOutputValidator.Validate(output, step.Role, Context(built));
                var code = built is null ? ReviewErrorCodes.VersionUnreadable : check is null || check.Failed ? ReviewErrorCodes.OutputInvalid : null;
                turn.Finish(ticket.LeaseOwner, code is null ? AgentTurnStatus.Completed : AgentTurnStatus.Failed, code);

                var now = time.GetUtcNow();
                var usageJson = command.Usage?.GetRawText();
                var attributed = await reviews.FindReviewRequesterAsync(ticket.TurnId, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("A review turn always has a chain.");
                var request = new ModelCallBudgetRequest(ticket.TurnId, ticket.ConversationId, attributed, sequence, attempt, ModelCallScope.RequestReview);
                var settled = await budget.SettleAsync(request, usageJson, command.ServedModel, ct).ConfigureAwait(false);
                turns.AddModelCall(AgentModelCall.Record(
                    ticket.TurnId, sequence, attempt, command.StopReason, command.ServedModel, usageJson,
                    AgentModelCallComplete.Tokens(command.Usage, "cache_read_input_tokens"), AgentModelCallComplete.Tokens(command.Usage, "cache_creation_input_tokens"), settled, systemNoticeCode: null, now));
                if (code is null)
                {
                    AddFindings(step, check!, built!);
                }

                await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                var context = new ReviewStepContext(step.ChainId, ticket.ConversationId, turn.SenderRoles, turn.SenderSessionIssuedAtUtc);
                await ends.RecordAsync(
                    context, new StepEnd(step.Step, code is null ? ReviewStepOutcome.Ran : ReviewStepOutcome.Failed, code), turn.PromptVersion,
                    check?.RefusedCount ?? 0, built?.Input.CutCount ?? 0, ct).ConfigureAwait(false);
                completed = new ModelCallCompleted(0, Withheld: false, code);
            },
            cancellationToken).ConfigureAwait(false);
        return completed ?? throw new InvalidOperationException("The unit of work returned without running the operation.");
    }

    private void AddFindings(ReviewTurnStep step, ReviewOutputCheck check, ReviewStepInput built)
    {
        var values = built.Fields.ToDictionary(f => f.Field, f => f.Value, StringComparer.Ordinal);
        foreach (var target in built.Version.Draft.Targets)
        {
            values[ReviewFields.Target(target.ResourceRef)] = target.Name;
        }

        // The preview as a whole has no single value; step 0's preview findings name each resource instead.
        values[ReviewFields.Preview] = string.Empty;
        var closed = built.Version.StepZero.Parameters.Where(p => p.IsClosedValue).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var earlier = built.Findings.Where(f => f.Step < step.Step).ToList();
        foreach (var finding in check.Findings.DistinctBy(f => (f.Code, f.Field)))
        {
            var subject = ReviewSubject.Hash(finding.Code, finding.Field, values[finding.Field]);
            var tier = finding.Code == ReviewFindingCodes.ParameterNotFromRequester && closed.Contains(finding.Field) ? ReviewFindingTier.Informational : ReviewFindingTier.MustAnswer;
            var duplicate = ReviewChainRules.DuplicateOf(earlier, subject);
            reviews.AddFinding(ReviewFinding.Record(
                step.ChainId, step.Step, finding.Code, tier, finding.Field, subject, finding.EvidenceRefsJson, duplicateOfFindingId: duplicate is null ? null : duplicate.DuplicateOfFindingId ?? duplicate.Id));
        }

        foreach (var dispute in check.Disputes.DistinctBy(d => d.FindingId))
        {
            var disputed = built.Findings.Single(f => f.Id == dispute.FindingId);
            reviews.AddFinding(ReviewFinding.Record(
                step.ChainId, step.Step, disputed.Code, disputed.Tier, disputed.Field, disputed.Subject, dispute.EvidenceRefsJson, disputesFindingId: disputed.Id));
        }
    }

    private static ReviewOutputContext Context(ReviewStepInput built)
    {
        var rows = built.Version.Rows;
        return new ReviewOutputContext(
            built.Fields.Select(f => f.Field).Concat(built.Version.Draft.Targets.Select(t => ReviewFields.Target(t.ResourceRef))).Append(ReviewFields.Preview).ToHashSet(StringComparer.Ordinal),
            rows.Where(r => r.Origin == MessageOrigin.UserTyped).Select(r => r.Sequence).ToHashSet(),
            rows.Where(r => r.Origin == MessageOrigin.ToolResults).SelectMany(r => ToolUseIds(r.ContentJson)).ToHashSet(StringComparer.Ordinal),
            built.Findings.Where(f => f.Step == 2 && !f.IsDispute).Select(f => f.Id).ToHashSet());
    }

    private static List<string> ToolUseIds(string contentJson)
    {
        using var content = JsonDocument.Parse(contentJson);
        return content.RootElement.ValueKind != JsonValueKind.Array
            ? []
            : [.. content.RootElement.EnumerateArray()
                .Where(b => b.ValueKind == JsonValueKind.Object && b.TryGetProperty("tool_use_id", out var id) && id.ValueKind == JsonValueKind.String)
                .Select(b => b.GetProperty("tool_use_id").GetString()!)];
    }

    private async Task<ModelCallCompleted> StoredAsync(ReviewTurnStep step, CancellationToken cancellationToken)
    {
        var outcome = (await reviews.ListOutcomesAsync(step.ChainId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(o => o.Step == step.Step)
            ?? throw AgentErrors.LeaseLostError();
        return new ModelCallCompleted(0, Withheld: false, outcome.Outcome == ReviewStepOutcome.Ran ? null : outcome.ReasonCode);
    }

    private sealed record ReviewTurnStep(int ChainId, int Step, ReviewerRole Role);
}
