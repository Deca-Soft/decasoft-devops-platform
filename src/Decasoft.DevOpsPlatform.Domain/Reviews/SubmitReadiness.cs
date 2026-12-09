namespace Decasoft.DevOpsPlatform.Domain.Reviews;

/// <summary>A stored answer with the finding it answers and the request version of that finding's chain.</summary>
public sealed record RecordedAnswer(int Id, int UserId, ReviewAnswerKind Kind, string? Reason, int? CarriedFromAnswerId, ChainFinding Finding, int ChainId, int RequestVersion);

/// <param name="Answer">The finding's own answer, the one it shares as a duplicate, or one an earlier version's same subject carries.</param>
/// <param name="Carried">The answer is an earlier chain's, stored for this finding only when the version is submitted.</param>
public sealed record AnsweredFinding(ChainFinding Finding, bool Disputed, RecordedAnswer? Answer, bool Carried);

/// <summary>
/// Whether a chain lets its version be submitted (docs/23 §4.4 "Submit"): finished, every must-answer finding answered, its own or
/// carried, and the informational findings acknowledged. Steps that did not run leave Submit open with "AI check unavailable".
/// </summary>
public sealed record SubmitReadiness(bool Finished, IReadOnlyList<AnsweredFinding> Findings, bool NeedsAcknowledgement, IReadOnlyList<StepEnd> NotRun)
{
    public bool AllAnswered => Findings.All(f => f.Finding.Tier != ReviewFindingTier.MustAnswer || f.Answer is not null);

    public bool CanSubmit => Finished && AllAnswered && !NeedsAcknowledgement;

    public bool CapReached => NotRun.Count > 0 && NotRun.All(o => o.Outcome == ReviewStepOutcome.CapReached);

    public bool Unavailable => NotRun.Count > 0 && !CapReached;

    /// <param name="answers">The request's answers on its side, of any chain.</param>
    public static SubmitReadiness Of(
        int chainId, IReadOnlyCollection<StepEnd> outcomes, IReadOnlyList<ChainFinding> findings, IReadOnlyCollection<RecordedAnswer> answers, bool acknowledged)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(answers);
        var own = answers.Where(a => a.ChainId == chainId).ToDictionary(a => a.Finding.Id);
        var shown = ReviewChainRules.Shown(findings).Where(s => s.Finding.NeedsOwnAnswer).ToList();
        var listed = shown.Select(s =>
        {
            if (s.Finding.Tier != ReviewFindingTier.MustAnswer)
            {
                return new AnsweredFinding(s.Finding, s.Disputed, null, Carried: false);
            }

            if (own.TryGetValue(s.Finding.Id, out var answer))
            {
                return new AnsweredFinding(s.Finding, s.Disputed, answer, Carried: false);
            }

            // A production answer is bound to its own version and environment; only a typed reason carries.
            var carried = ReviewFindingCodes.IsProduction(s.Finding.Code) ? null : answers
                .Where(a => a.ChainId < chainId && a.Kind == ReviewAnswerKind.Reason && a.Finding.Subject.AsSpan().SequenceEqual(s.Finding.Subject))
                .OrderByDescending(a => a.Id)
                .FirstOrDefault();
            return new AnsweredFinding(s.Finding, s.Disputed, carried, Carried: carried is not null);
        }).ToList();
        var notRun = outcomes.Where(o => o.Step >= 1 && o.Outcome is not (ReviewStepOutcome.Ran or ReviewStepOutcome.NotNeeded)).OrderBy(o => o.Step).ToList();
        return new SubmitReadiness(
            ReviewChainRules.IsFinished(outcomes), listed, !acknowledged && listed.Any(f => f.Finding.Tier == ReviewFindingTier.Informational), notRun);
    }
}
