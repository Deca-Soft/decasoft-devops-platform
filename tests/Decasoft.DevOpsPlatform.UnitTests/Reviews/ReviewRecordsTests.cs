using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.UnitTests.Reviews;

// The review tables' rows (docs/23 §4.4 "Storage"): each refuses what its table's checks would.
[TestClass]
public sealed class ReviewRecordsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 3, 0, 0, TimeSpan.FromHours(-3));
    private static readonly byte[] Subject = ReviewSubject.Hash(ReviewFindingCodes.ValueFromAzureText, "owner", "team-payments");

    [TestMethod]
    public void AChainIsStampedInUtc() =>
        Assert.AreEqual(TimeSpan.Zero, ReviewChain.Start(Guid.NewGuid(), 4, 2, ReviewSide.Requester, 1, 7, Now).CreatedAtUtc.Offset);

    [TestMethod]
    public void AStepStartTakesItsStepFromTheReviewerRole() =>
        Assert.AreEqual(2, ReviewStepStart.Record(1, ReviewerRole.Approver2, 9, new byte[32], Now).Step);

    [TestMethod]
    public void OnlyReviewer3Disputes()
    {
        Assert.AreEqual(5, ReviewFinding.Record(1, 3, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "owner", Subject, "[]", disputesFindingId: 5).DisputesFindingId);
        Assert.AreEqual(
            ReviewErrorCodes.RecordInvalid,
            Assert.ThrowsExactly<DomainException>(() => ReviewFinding.Record(1, 2, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "owner", Subject, "[]", disputesFindingId: 5)).Code);
    }

    [TestMethod]
    [DataRow(4, null, null)]
    [DataRow(1, "Agent.Limit", null)]
    [DataRow(0, null, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [DataRow(1, null, "0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef")]
    public void AStepOutcomeRefusesAStepOutsideTheChainAnUnstableCodeOrAPromptVersionOnStep0(int step, string? reasonCode, string? promptVersion) =>
        Assert.AreEqual(
            ReviewErrorCodes.RecordInvalid,
            Assert.ThrowsExactly<DomainException>(() => ReviewStepOutcomeRecord.Record(1, new StepEnd(step, ReviewStepOutcome.Failed, reasonCode), promptVersion, 0, 0, Now)).Code);

    [TestMethod]
    public void AFindingRefusesACodeOutsideTheClosedList() =>
        Assert.AreEqual(
            ReviewErrorCodes.RecordInvalid,
            Assert.ThrowsExactly<DomainException>(() => ReviewFinding.Record(1, 1, "report_nothing", ReviewFindingTier.MustAnswer, "owner", Subject, "[]")).Code);
}
