using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.UnitTests.Reviews;

// The chain's order, disputes and answers (docs/23 §4.4; docs/09 §1; DOP-164 done-when 3, 4, 5 and 7).
[TestClass]
public sealed class ReviewChainRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    public static IEnumerable<object[]> EveryEndOfReviewer1 =>
    [
        [ReviewStepOutcome.Ran, null!],
        [ReviewStepOutcome.Failed, "agent.turn_timed_out"],
        [ReviewStepOutcome.Failed, "claude.refused"],
        [ReviewStepOutcome.NotFinished, ReviewErrorCodes.TurnInterrupted],
        [ReviewStepOutcome.LimitReached, ReviewErrorCodes.LimitRefused],
    ];

    [TestMethod]
    public void Reviewer1AlwaysFollowsStep0()
    {
        var next = ReviewChainRules.After(new StepEnd(0, ReviewStepOutcome.Ran, null), [Finding(1, 0, ReviewFindingCodes.ProductionEnvironment, "environment")]);

        Assert.AreEqual(1, next.NextStep);
        Assert.IsEmpty(next.AlsoEnded);
    }

    [TestMethod]
    [DynamicData(nameof(EveryEndOfReviewer1))]
    public void Reviewer2RunsWhateverReviewer1Returned(ReviewStepOutcome outcome, string? reasonCode)
    {
        var next = ReviewChainRules.After(new StepEnd(1, outcome, reasonCode), []);

        Assert.AreEqual(2, next.NextStep, $"{outcome} {reasonCode}");
        Assert.IsEmpty(next.AlsoEnded);
    }

    [TestMethod]
    public void Reviewer3RunsOnlyOnAFindingOfReviewer2ThatStep0AndReviewer1DidNotRaise()
    {
        var step0 = Finding(1, 0, ReviewFindingCodes.ValueFromAzureText, "owner");
        var reviewer1 = Finding(2, 1, ReviewFindingCodes.ChangeLargerThanAsked, "preview");
        var repeated = Finding(3, 2, ReviewFindingCodes.ValueFromAzureText, "owner") with { DuplicateOfFindingId = 1 };
        var fresh = Finding(4, 2, ReviewFindingCodes.ParameterNotFromRequester, "sku");

        var onlyRepeats = ReviewChainRules.After(new StepEnd(2, ReviewStepOutcome.Ran, null), [step0, reviewer1, repeated]);
        var withNew = ReviewChainRules.After(new StepEnd(2, ReviewStepOutcome.Ran, null), [step0, reviewer1, repeated, fresh]);
        var nothing = ReviewChainRules.After(new StepEnd(2, ReviewStepOutcome.Ran, null), [step0]);

        Assert.IsNull(onlyRepeats.NextStep);
        Assert.AreEqual(new StepEnd(3, ReviewStepOutcome.NotNeeded, null), onlyRepeats.AlsoEnded.Single());
        Assert.IsNull(nothing.NextStep);
        Assert.AreEqual(ReviewStepOutcome.NotNeeded, nothing.AlsoEnded.Single().Outcome);
        Assert.AreEqual(3, withNew.NextStep);
        Assert.IsEmpty(withNew.AlsoEnded);
    }

    [TestMethod]
    public void Reviewer3IsNotNeededAfterAReviewer2ThatDidNotRun()
    {
        var next = ReviewChainRules.After(new StepEnd(2, ReviewStepOutcome.Failed, "agent.turn_timed_out"), []);

        Assert.IsNull(next.NextStep);
        Assert.AreEqual(new StepEnd(3, ReviewStepOutcome.NotNeeded, null), next.AlsoEnded.Single());
    }

    [TestMethod]
    public void AnEndedSessionEndsEveryRemainingStepWithTheSameOutcome()
    {
        var next = ReviewChainRules.After(new StepEnd(1, ReviewStepOutcome.Failed, ReviewErrorCodes.SessionEnded), []);

        Assert.IsNull(next.NextStep);
        CollectionAssert.AreEqual(
            new[] { new StepEnd(2, ReviewStepOutcome.Failed, ReviewErrorCodes.SessionEnded), new StepEnd(3, ReviewStepOutcome.Failed, ReviewErrorCodes.SessionEnded) },
            next.AlsoEnded.ToArray());
    }

    [TestMethod]
    public void ADuplicateIsTheEarliestFindingWithTheSameSubjectStep0Included()
    {
        var step0 = Finding(1, 0, ReviewFindingCodes.ValueFromAzureText, "owner");
        var later = Finding(2, 1, ReviewFindingCodes.ValueFromAzureText, "owner");

        Assert.AreEqual(1, ReviewChainRules.DuplicateOf([step0, later], step0.Subject)?.Id);
        Assert.IsNull(ReviewChainRules.DuplicateOf([step0], Finding(9, 2, ReviewFindingCodes.ValueFromAzureText, "sku").Subject));
    }

    [TestMethod]
    public void AReviewer3DisputeNeverRemovesAFindingOrLowersItsTier()
    {
        var step0 = Finding(1, 0, ReviewFindingCodes.ProductionEnvironment, "environment");
        var reviewer2 = Finding(2, 2, ReviewFindingCodes.ParameterNotFromRequester, "sku");
        var disputeOfStep0 = Finding(3, 3, ReviewFindingCodes.ProductionEnvironment, "environment") with { DisputesFindingId = 1 };
        var disputeOfReviewer2 = Finding(4, 3, ReviewFindingCodes.ParameterNotFromRequester, "sku") with { DisputesFindingId = 2, Tier = ReviewFindingTier.Informational };

        var shown = ReviewChainRules.Shown([step0, reviewer2, disputeOfStep0, disputeOfReviewer2]);

        Assert.AreEqual("1,2", string.Join(",", shown.Select(s => s.Finding.Id)), "A dispute is a mark on a finding, never a finding of its own or a removal.");
        Assert.IsTrue(shown.All(s => s.Finding.Tier == ReviewFindingTier.MustAnswer), "No dispute lowers a tier.");
        Assert.IsFalse(shown.Single(s => s.Finding.Id == 1).Disputed, "Reviewer 3 may dispute only reviewer 2's findings.");
        Assert.IsTrue(shown.Single(s => s.Finding.Id == 2).Disputed);
    }

    [TestMethod]
    public void AChainIsFinishedWhenEveryStepHasAnOutcomeAndCompletedWhenReviewers1And2Ran()
    {
        StepEnd[] completed = [new(0, ReviewStepOutcome.Ran, null), new(1, ReviewStepOutcome.Ran, null), new(2, ReviewStepOutcome.Ran, null), new(3, ReviewStepOutcome.NotNeeded, null)];
        StepEnd[] unavailable = [new(0, ReviewStepOutcome.Ran, null), new(1, ReviewStepOutcome.NotFinished, ReviewErrorCodes.TurnInterrupted), new(2, ReviewStepOutcome.Ran, null), new(3, ReviewStepOutcome.NotNeeded, null)];
        StepEnd[] noReviewer = [new(0, ReviewStepOutcome.Ran, null), new(1, ReviewStepOutcome.LimitReached, ReviewErrorCodes.ChainsPerDay), new(2, ReviewStepOutcome.LimitReached, ReviewErrorCodes.ChainsPerDay), new(3, ReviewStepOutcome.LimitReached, ReviewErrorCodes.ChainsPerDay)];

        Assert.IsTrue(ReviewChainRules.IsFinished(completed) && ReviewChainRules.IsCompleted(completed));
        Assert.IsTrue(ReviewChainRules.IsFinished(unavailable));
        Assert.IsFalse(ReviewChainRules.IsCompleted(unavailable));
        Assert.IsFalse(ReviewChainRules.IsFinished(completed[..3]));
        Assert.IsFalse(ReviewChainRules.MayRunAgain(unavailable), "Reviewer 2 ran.");
        Assert.IsTrue(ReviewChainRules.MayRunAgain(noReviewer));
    }

    [TestMethod]
    [DataRow(ReviewFindingCodes.ProductionEnvironment)]
    [DataRow(ReviewFindingCodes.ProductionTarget)]
    public void AProductionFindingIsAnsweredOnlyByYesProduction(string code)
    {
        var finding = Finding(1, 0, code, "environment");

        var refused = Assert.ThrowsExactly<DomainException>(() => ReviewFindingAnswer.WithReason(finding, 7, "It is not prod, this is a test.", Now));
        var answer = ReviewFindingAnswer.YesProduction(finding, 7, Now);

        Assert.AreEqual(ReviewErrorCodes.ProductionNeedsButton, refused.Code);
        Assert.AreEqual(ReviewAnswerKind.ProductionConfirmed, answer.Kind);
        Assert.IsNull(answer.Reason);
        Assert.IsNull(ReviewFindingAnswer.CarriedFrom(Finding(5, 0, code, "environment"), answer, finding, Now), "Yes, production binds to its own version.");
    }

    [TestMethod]
    public void YesProductionAnswersNoOtherFindingAndAReasonIsShortPlainText()
    {
        var finding = Finding(1, 0, ReviewFindingCodes.ValueFromAzureText, "appServicePlan");

        Assert.AreEqual(ReviewErrorCodes.NotProduction, Assert.ThrowsExactly<DomainException>(() => ReviewFindingAnswer.YesProduction(finding, 7, Now)).Code);
        Assert.AreEqual(ReviewErrorCodes.AnswerInvalid, Assert.ThrowsExactly<DomainException>(() => ReviewFindingAnswer.WithReason(finding, 7, new string('a', 301), Now)).Code);
        Assert.AreEqual(ReviewErrorCodes.AnswerInvalid, Assert.ThrowsExactly<DomainException>(() => ReviewFindingAnswer.WithReason(finding, 7, "  ", Now)).Code);

        var answer = ReviewFindingAnswer.WithReason(finding, 7, "the existing plan I named", Now);
        var carried = ReviewFindingAnswer.CarriedFrom(Finding(5, 0, ReviewFindingCodes.ValueFromAzureText, "appServicePlan"), answer, finding, Now);

        Assert.AreEqual("the existing plan I named", carried?.Reason);
        Assert.AreEqual(5, carried?.FindingId);
    }

    private static ChainFinding Finding(int id, int step, string code, string field) =>
        new(id, step, code, ReviewFindingTier.MustAnswer, field, ReviewSubject.Hash(code, field, "value"));
}
