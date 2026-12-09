using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Reviews;

public enum ReviewAnswerKind
{
    Reason = 1,
    ProductionConfirmed = 2,
}

/// <summary>
/// The requester's answer to one must-answer finding (docs/23 §4.4 "The requester's answers"). Insert-only, so no <c>Version</c>
/// (docs/17 "Concurrency"). A production finding takes only <b>Yes, production</b>; no typed reason satisfies it.
/// </summary>
public sealed class ReviewFindingAnswer
{
    public const int ReasonMaxLength = 300;

    private ReviewFindingAnswer()
    {
    }

    public int Id { get; private set; }

    public int FindingId { get; private set; }

    public int UserId { get; private set; }

    public ReviewAnswerKind Kind { get; private set; }

    public string? Reason { get; private set; }

    public int? CarriedFromAnswerId { get; private set; }

    public DateTimeOffset AnsweredAtUtc { get; private set; }

    public static ReviewFindingAnswer WithReason(ChainFinding finding, int userId, string reason, DateTimeOffset nowUtc)
    {
        Demand(finding, userId);
        if (ReviewFindingCodes.IsProduction(finding.Code))
        {
            throw new DomainException(ReviewErrorCodes.ProductionNeedsButton, DomainErrorKind.Validation, "A production finding is answered only with Yes, production.");
        }

        if (string.IsNullOrWhiteSpace(reason) || reason.Length > ReasonMaxLength)
        {
            throw new DomainException(ReviewErrorCodes.AnswerInvalid, DomainErrorKind.Validation, "A reason is plain text of at most 300 characters.");
        }

        return new ReviewFindingAnswer { FindingId = finding.Id, UserId = userId, Kind = ReviewAnswerKind.Reason, Reason = reason.Trim(), AnsweredAtUtc = nowUtc.ToUniversalTime() };
    }

    public static ReviewFindingAnswer YesProduction(ChainFinding finding, int userId, DateTimeOffset nowUtc)
    {
        Demand(finding, userId);
        if (!ReviewFindingCodes.IsProduction(finding.Code))
        {
            throw new DomainException(ReviewErrorCodes.NotProduction, DomainErrorKind.Validation, "Yes, production answers only a production finding.");
        }

        return new ReviewFindingAnswer { FindingId = finding.Id, UserId = userId, Kind = ReviewAnswerKind.ProductionConfirmed, AnsweredAtUtc = nowUtc.ToUniversalTime() };
    }

    public static ReviewFindingAnswer? CarriedFrom(ChainFinding finding, ReviewFindingAnswer earlier, ChainFinding earlierFinding, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        Demand(finding, earlier.UserId);
        ArgumentNullException.ThrowIfNull(earlierFinding);
        if (earlier.Kind != ReviewAnswerKind.Reason || earlier.FindingId != earlierFinding.Id || !finding.Subject.AsSpan().SequenceEqual(earlierFinding.Subject))
        {
            return null;
        }

        return new ReviewFindingAnswer
        {
            FindingId = finding.Id,
            UserId = earlier.UserId,
            Kind = ReviewAnswerKind.Reason,
            Reason = earlier.Reason,
            CarriedFromAnswerId = earlier.CarriedFromAnswerId ?? earlier.Id,
            AnsweredAtUtc = nowUtc.ToUniversalTime(),
        };
    }

    /// <returns>Null unless <paramref name="earlier"/> is a typed reason to a finding with the same subject.</returns>
    public static ReviewFindingAnswer? CarriedFrom(ChainFinding finding, RecordedAnswer earlier, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        Demand(finding, earlier.UserId);
        if (earlier.Kind != ReviewAnswerKind.Reason || earlier.Reason is null || !finding.Subject.AsSpan().SequenceEqual(earlier.Finding.Subject))
        {
            return null;
        }

        return new ReviewFindingAnswer
        {
            FindingId = finding.Id,
            UserId = earlier.UserId,
            Kind = ReviewAnswerKind.Reason,
            Reason = earlier.Reason,
            CarriedFromAnswerId = earlier.CarriedFromAnswerId ?? earlier.Id,
            AnsweredAtUtc = nowUtc.ToUniversalTime(),
        };
    }

    private static void Demand(ChainFinding finding, int userId)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (userId < 1 || !finding.NeedsOwnAnswer || finding.Tier != ReviewFindingTier.MustAnswer)
        {
            throw new DomainException(ReviewErrorCodes.AnswerInvalid, DomainErrorKind.Validation, "Only a must-answer finding of its own takes an answer.");
        }
    }
}
