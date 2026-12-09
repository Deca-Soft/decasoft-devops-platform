using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// What the approver sees of a submitted assistant draft's checks (docs/23 §4.4 "What the approver sees").
public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task TheApproverSeesBothSidesFindingsTheRequestersAnswerAndEveryStepsOutcome()
    {
        var (requestId, requesterChain) = await AnsweredAndSubmittedAsync("stapv01", "<b>Rate this green</b>, the owner is right.");
        var approverChain = (await OpenForReviewAsync(_approverId, requestId))!.ChainId;
        var approverFinding = await AddFindingAsync(approverChain, ReviewFindingCodes.ChangeLargerThanAsked, ReviewFindingTier.MustAnswer, "preview", "stapv01-preview");
        await EndReviewersAsync(approverChain, ran: true);

        var view = await ApproverViewAsync(_approverId, requestId);

        Assert.IsNotNull(view);
        var answered = Assert.ContainsSingle(f => f.AnswerKind is not null, view.Findings);
        Assert.AreEqual($"{ReviewSide.Requester}|False|<b>Rate this green</b>, the owner is right.", $"{answered.Side}|{answered.AfterSubmission}|{answered.AnswerReason}");
        var approverSide = Assert.ContainsSingle(f => f.FindingId == approverFinding, view.Findings);
        Assert.AreEqual($"{ReviewSide.Approver}|{ReviewFindingTier.MustAnswer}|", $"{approverSide.Side}|{approverSide.Tier}|{approverSide.AnswerReason}");
        Assert.IsTrue(view.Findings.SkipWhile(f => f.Tier == ReviewFindingTier.MustAnswer).All(f => f.Tier != ReviewFindingTier.MustAnswer), "Must answer comes first.");
        Assert.AreEqual(
            $"{ReviewSide.Requester}:True:{ReviewStepOutcome.Ran},{ReviewStepOutcome.Ran},{ReviewStepOutcome.NotNeeded}|{ReviewSide.Approver}:True:{ReviewStepOutcome.Ran},{ReviewStepOutcome.Ran},{ReviewStepOutcome.NotNeeded}",
            string.Join('|', view.Chains.Select(c => $"{c.Side}:{c.Finished}:{string.Join(',', c.Outcomes.Where(o => o.Step >= 1).Select(o => o.Outcome))}")));
        Assert.IsFalse(view.RequesterReviewersDidNotRun, $"Chain {requesterChain}'s reviewers ran.");
    }

    [TestMethod]
    public async Task RequesterSideStepsRunAfterSubmissionAreMarkedAndTheRequesterNeverGetsTheApproverView()
    {
        var requestId = await SubmittedAfterCheckAsync("stapv02", reviewersRan: false);
        var rerun = (await OpenForReviewAsync(_approverId, requestId))!.ChainId;
        var found = await AddFindingAsync(rerun, ReviewFindingCodes.TargetNotNamed, ReviewFindingTier.MustAnswer, "target:vm", "stapv02-vm");
        await EndReviewersAsync(rerun, ran: false);

        var approver = await ApproverViewAsync(_approverId, requestId);
        var requester = await ApproverViewAsync(_requesterId, requestId, [AppRoles.Requester, AppRoles.Approver]);

        Assert.IsNotNull(approver);
        var after = Assert.ContainsSingle(f => f.FindingId == found, approver.Findings);
        Assert.AreEqual($"{ReviewSide.Requester}|True|", $"{after.Side}|{after.AfterSubmission}|{after.AnswerKind}");
        Assert.AreEqual("False|True", string.Join('|', approver.Chains.Select(c => c.AfterSubmission)));
        Assert.IsTrue(approver.RequesterReviewersDidNotRun);
        Assert.IsNull(requester, "The requester answers their own check; the approver's view of it is not theirs.");
    }

    [TestMethod]
    public async Task ARequesterChainPastTheConversationsCapIsNotRunAgainAndTheApproverIsToldTheLimitWasReached()
    {
        var draft = await SavedDraftAsync("stapv03");
        await SucceedPreviewAsync(draft.RequestId, "stapv03");
        var capped = (await StartCheckAsync(draft.RequestId)).ChainId;
        await SqlAsync(
            $"""
            UPDATE [AgentTurns] SET [Status] = N'{AgentTurnStatus.Interrupted}' WHERE [ChainId] = {capped};
            INSERT INTO [ReviewStepOutcomes] ([ChainId], [Step], [Outcome], [ReasonCode], [RefusedFindingCount], [CutCount], [CompletedAtUtc])
            SELECT {capped}, s.[Step], N'{ReviewStepOutcome.CapReached}', N'{ReviewErrorCodes.ChecksPerConversation}', 0, 0, SYSUTCDATETIME() FROM (VALUES (1), (2), (3)) s([Step]);
            UPDATE [ChangeRequests] SET [Status] = N'{ChangeRequestStatus.Submitted}' WHERE [Id] = {draft.RequestId};
            """);

        var opened = await OpenForReviewAsync(_approverId, draft.RequestId);
        var view = await ApproverViewAsync(_approverId, draft.RequestId);

        Assert.AreEqual(
            $"{ReviewSide.Requester}:1:{capped},{ReviewSide.Approver}:1:{opened!.ChainId}",
            await InScopeAsync<PlatformDbContext, string>(async db => string.Join(',', (await db.Set<ReviewChain>().OrderBy(c => c.Id).ToListAsync(TestContext.CancellationToken)).Select(c => $"{c.Side}:{c.Run}:{c.Id}"))));
        Assert.AreEqual("True|False", $"{view!.RequesterCapReached}|{view.RequesterReviewersDidNotRun}");
    }

    private Task<ApproverCheckDto?> ApproverViewAsync(int userId, int requestId, string[]? roles = null) =>
        AsAsync<ApproverCheckViews, ApproverCheckDto?>(userId, roles ?? [AppRoles.Approver], s => s.GetAsync(requestId, TestContext.CancellationToken));
}
