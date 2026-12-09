using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.UnitTests.Reviews;

// Submit's compare-and-set over the chain (docs/23 §4.4 "Submit", "The requester's answers"; DOP-164 part E).
[TestClass]
public sealed class SubmitReadinessTests
{
    private static readonly IReadOnlyList<StepEnd> AllRan =
        [new(0, ReviewStepOutcome.Ran, null), new(1, ReviewStepOutcome.Ran, null), new(2, ReviewStepOutcome.Ran, null), new(3, ReviewStepOutcome.NotNeeded, null)];

    [TestMethod]
    public void AChainThatIsNotFinishedNeverLetsTheVersionBeSubmitted()
    {
        var readiness = SubmitReadiness.Of(5, AllRan.Take(2).ToList(), [], [], acknowledged: false);

        Assert.IsFalse(readiness.CanSubmit);
    }

    [TestMethod]
    public void EveryMustAnswerFindingNeedsAnAnswerAndTheInformationalOnesOneAcknowledgement()
    {
        IReadOnlyList<ChainFinding> findings = [Must(10, "owner"), Info(11, "sku")];
        var unanswered = SubmitReadiness.Of(5, AllRan, findings, [], acknowledged: false);
        var answered = SubmitReadiness.Of(5, AllRan, findings, [Answer(1, findings[0], chainId: 5)], acknowledged: false);
        var both = SubmitReadiness.Of(5, AllRan, findings, [Answer(1, findings[0], chainId: 5)], acknowledged: true);

        Assert.AreEqual("False|True|False|True|True", $"{unanswered.CanSubmit}|{unanswered.NeedsAcknowledgement}|{answered.CanSubmit}|{answered.AllAnswered}|{both.CanSubmit}");
    }

    [TestMethod]
    public void ADuplicateSharesItsFirstFindingsAnswerAndADisputeTakesNone()
    {
        var first = Must(10, "owner");
        IReadOnlyList<ChainFinding> findings = [first, Must(12, "owner", step: 1) with { DuplicateOfFindingId = 10 }, Must(13, "owner", step: 3) with { DisputesFindingId = 10 }];

        var readiness = SubmitReadiness.Of(5, AllRan, findings, [Answer(1, first, chainId: 5)], acknowledged: false);

        Assert.AreEqual("10", string.Join(',', readiness.Findings.Select(f => f.Finding.Id)));
        Assert.IsTrue(readiness.CanSubmit);
    }

    [TestMethod]
    public void AnEarlierChainsReasonCarriesToTheSameSubjectButNotToAnotherOrFromALaterChain()
    {
        var earlier = Must(3, "owner");
        var later = Must(30, "owner");
        IReadOnlyList<ChainFinding> findings = [Must(10, "owner"), Must(11, "tags")];

        var readiness = SubmitReadiness.Of(5, AllRan, findings, [Answer(1, earlier, chainId: 2), Answer(2, later, chainId: 9)], acknowledged: false);

        Assert.AreEqual("10:1:True,11::False", string.Join(',', readiness.Findings.Select(f => $"{f.Finding.Id}:{f.Answer?.Id}:{f.Carried}")));
        Assert.IsFalse(readiness.CanSubmit, "The other subject is still unanswered.");
    }

    [TestMethod]
    public void YesProductionNeverCarriesToALaterVersion()
    {
        var earlier = Must(3, "environment", ReviewFindingCodes.ProductionEnvironment);

        var readiness = SubmitReadiness.Of(
            5, AllRan, [Must(10, "environment", ReviewFindingCodes.ProductionEnvironment)], [Answer(1, earlier, chainId: 2) with { Kind = ReviewAnswerKind.ProductionConfirmed, Reason = null }], acknowledged: false);

        Assert.IsNull(readiness.Findings.Single().Answer);
    }

    [TestMethod]
    public void ReviewersThatDidNotRunLeaveSubmitOpenAsUnavailableAndTheCapIsToldApart()
    {
        IReadOnlyList<StepEnd> failed = [AllRan[0], new(1, ReviewStepOutcome.Failed, "agent.busy"), new(2, ReviewStepOutcome.NotFinished, ReviewErrorCodes.TurnInterrupted), AllRan[3]];
        IReadOnlyList<StepEnd> capped = [AllRan[0], .. Enumerable.Range(1, 3).Select(s => new StepEnd(s, ReviewStepOutcome.CapReached, ReviewErrorCodes.ChecksPerConversation))];

        var unavailable = SubmitReadiness.Of(5, failed, [], [], acknowledged: false);
        var cap = SubmitReadiness.Of(5, capped, [], [], acknowledged: false);
        var clean = SubmitReadiness.Of(5, AllRan, [], [], acknowledged: false);

        Assert.AreEqual("True|True|False|1,2", $"{unavailable.CanSubmit}|{unavailable.Unavailable}|{unavailable.CapReached}|{string.Join(',', unavailable.NotRun.Select(s => s.Step))}");
        Assert.AreEqual("True|False|True", $"{cap.CanSubmit}|{cap.Unavailable}|{cap.CapReached}");
        Assert.AreEqual("True|False|False", $"{clean.CanSubmit}|{clean.Unavailable}|{clean.CapReached}");
    }

    [TestMethod]
    public void ACarriedAnswerIsStoredWithItsFirstAnswerAndOnlyForTheSameSubject()
    {
        var root = Answer(1, Must(3, "owner"), chainId: 2);
        var carriedOnce = Answer(7, Must(8, "owner"), chainId: 4) with { CarriedFromAnswerId = 1 };

        var stored = ReviewFindingAnswer.CarriedFrom(Must(10, "owner"), carriedOnce, DateTimeOffset.UnixEpoch);
        var other = ReviewFindingAnswer.CarriedFrom(Must(11, "tags"), root, DateTimeOffset.UnixEpoch);

        Assert.AreEqual("10|1|checked", $"{stored?.FindingId}|{stored?.CarriedFromAnswerId}|{stored?.Reason}");
        Assert.IsNull(other);
    }

    private static ChainFinding Must(int id, string field, string code = ReviewFindingCodes.ValueFromAzureText, int step = 0) =>
        new(id, step, code, ReviewFindingTier.MustAnswer, field, ReviewSubject.Hash(code, field, "value"));

    private static ChainFinding Info(int id, string field) =>
        new(id, 0, ReviewFindingCodes.ParameterNotFromRequester, ReviewFindingTier.Informational, field, ReviewSubject.Hash(ReviewFindingCodes.ParameterNotFromRequester, field, "value"));

    private static RecordedAnswer Answer(int id, ChainFinding finding, int chainId) =>
        new(id, 4, ReviewAnswerKind.Reason, "checked", null, finding, chainId, chainId);
}
