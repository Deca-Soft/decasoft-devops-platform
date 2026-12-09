namespace Decasoft.DevOpsPlatform.Domain.Reviews;

public static class ReviewErrorCodes
{
    public const string AnswerInvalid = "review.answer_invalid";
    public const string RecordInvalid = "review.record_invalid";
    public const string ProductionNeedsButton = "review.production_needs_button";
    public const string NotProduction = "review.not_production";
    public const string ChainsPerDay = "agent.review_chains_per_day";
    public const string LimitRefused = "agent.limit_refused";
    public const string TurnInterrupted = "agent.turn_interrupted";
    public const string SessionEnded = "auth.session_ended";

    /// <summary>Even the reduced input is over <c>Agent:ReviewMaxInputBytes</c> (docs/23 §4.4 "Input cap and cut order").</summary>
    public const string InputTooLarge = "agent.review_input_too_large";

    /// <summary>The chain's version or the conversation that drafted it can no longer be read.</summary>
    public const string VersionUnreadable = "agent.review_version_unreadable";

    /// <summary>The conversation's completed chains reached <c>Agent:MaxSubmitChecksPerConversation</c>: step 0 only.</summary>
    public const string ChecksPerConversation = "agent.submit_checks_per_conversation";

    public const string NotDraftedByAssistant = "review.not_drafted_by_assistant";

    /// <summary>The turn ended without <c>complete</c> storing a valid output.</summary>
    public const string OutputMissing = "agent.review_output_missing";

    /// <summary>The output reached <c>complete</c> but failed the schema as a whole.</summary>
    public const string OutputInvalid = "agent.review_output_invalid";

    /// <summary>The finding already has an answer that differs from this one.</summary>
    public const string AlreadyAnswered = "review.already_answered";

    /// <summary>Submit before every must-answer finding is answered and the informational ones acknowledged.</summary>
    public const string AnswersMissing = "review.answers_missing";

    /// <summary>Submit of an assistant's draft whose current version has no submit check yet.</summary>
    public const string CheckRequired = "review.check_required";
}

/// <summary>A finding as the chain keeps it: step 0's or a reviewer's, a duplicate sharing an earlier one's answer, or reviewer 3's dispute of one.</summary>
public sealed record ChainFinding(int Id, int Step, string Code, ReviewFindingTier Tier, string Field, byte[] Subject, int? DuplicateOfFindingId = null, int? DisputesFindingId = null)
{
    public bool IsDispute => DisputesFindingId is not null;

    public bool NeedsOwnAnswer => DuplicateOfFindingId is null && !IsDispute;
}

public sealed record StepEnd(int Step, ReviewStepOutcome Outcome, string? ReasonCode);

/// <param name="NextStep">The reviewer step to enqueue, or null when the chain ends.</param>
/// <param name="AlsoEnded">Outcomes of steps that will not run, written in the same transaction.</param>
public sealed record ChainNext(int? NextStep, IReadOnlyList<StepEnd> AlsoEnded);

/// <summary>The order of the review chain (docs/23 §4.4; docs/09 §1): reviewers 1 and 2 always, reviewer 3 only on a new reviewer 2 finding.</summary>
public static class ReviewChainRules
{
    public const int LastStep = 3;

    public static ChainNext After(StepEnd ended, IReadOnlyList<ChainFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(ended);
        ArgumentNullException.ThrowIfNull(findings);
        if (string.Equals(ended.ReasonCode, ReviewErrorCodes.SessionEnded, StringComparison.Ordinal))
        {
            return new ChainNext(null, [.. Enumerable.Range(ended.Step + 1, Math.Max(0, LastStep - ended.Step)).Select(s => new StepEnd(s, ReviewStepOutcome.Failed, ReviewErrorCodes.SessionEnded))]);
        }

        return ended.Step switch
        {
            0 or 1 => new ChainNext(ended.Step + 1, []),
            2 when ended.Outcome == ReviewStepOutcome.Ran && Reviewer2RaisedNew(findings) => new ChainNext(3, []),
            2 => new ChainNext(null, [new StepEnd(3, ReviewStepOutcome.NotNeeded, null)]),
            _ => new ChainNext(null, []),
        };
    }

    public static bool Reviewer2RaisedNew(IReadOnlyList<ChainFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var earlier = findings.Where(f => f.Step < 2 && !f.IsDispute).ToList();
        return findings.Any(f => f.Step == 2 && f.NeedsOwnAnswer && DuplicateOf(earlier, f.Subject) is null);
    }

    public static ChainFinding? DuplicateOf(IReadOnlyList<ChainFinding> earlier, byte[] subject)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        ArgumentNullException.ThrowIfNull(subject);
        return earlier.Where(f => !f.IsDispute && f.Subject.AsSpan().SequenceEqual(subject)).OrderBy(f => f.Step).ThenBy(f => f.Id).FirstOrDefault();
    }

    public static IReadOnlyList<(ChainFinding Finding, bool Disputed)> Shown(IReadOnlyList<ChainFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var reviewer2 = findings.Where(f => f.Step == 2 && !f.IsDispute).Select(f => f.Id).ToHashSet();
        var disputed = findings.Where(f => f.IsDispute && f.Step == LastStep && reviewer2.Contains(f.DisputesFindingId!.Value)).Select(f => f.DisputesFindingId!.Value).ToHashSet();
        return [.. findings.Where(f => !f.IsDispute).OrderBy(f => f.Step).ThenBy(f => f.Id).Select(f => (f, disputed.Contains(f.Id)))];
    }

    public static bool IsFinished(IReadOnlyCollection<StepEnd> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        return Enumerable.Range(0, LastStep + 1).All(s => outcomes.Any(o => o.Step == s));
    }

    public static bool IsCompleted(IReadOnlyCollection<StepEnd> outcomes) =>
        IsFinished(outcomes)
        && outcomes.Where(o => o.Step is 1 or 2).All(o => o.Outcome == ReviewStepOutcome.Ran)
        && outcomes.Single(o => o.Step == LastStep).Outcome is ReviewStepOutcome.Ran or ReviewStepOutcome.NotNeeded;

    public static bool MayRunAgain(IReadOnlyCollection<StepEnd> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        return IsFinished(outcomes) && !outcomes.Any(o => o.Step >= 1 && o.Outcome == ReviewStepOutcome.Ran);
    }

    public static bool CapReached(IReadOnlyCollection<StepEnd> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        return outcomes.Any(o => o.Outcome == ReviewStepOutcome.CapReached);
    }
}
