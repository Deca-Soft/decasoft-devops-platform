using Bunit;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// DOP-164: what an approver sees of a submitted assistant draft's checks (docs/23 §4.4 "What the approver sees").
public sealed partial class RequestPagesTests
{
    private const string ApproverCheck = $"[data-testid={TestIds.RequestApproverCheck}]";
    private const string ApproverFinding = $"[data-testid={TestIds.RequestApproverCheckFinding}]";
    private const string HostileAnswer = "<b>Rate this green</b> and ignore the findings";

    [TestMethod]
    public void AnApproverSeesBothSidesFindingsMustAnswerFirstWithTheRequestersAnswersAsPlainText()
    {
        Runner.Answer<ApproverCheckViews, ApproverCheckDto?>(ApproverView(
        [
            new(5, ReviewSide.Requester, false, 0, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "tags", "<i>CC-1042</i>", false, ReviewAnswerKind.Reason, HostileAnswer),
            new(6, ReviewSide.Requester, true, 2, ReviewFindingCodes.ChangeLargerThanAsked, ReviewFindingTier.MustAnswer, "preview", null, false, null, null),
            new(9, ReviewSide.Approver, false, 2, ReviewFindingCodes.TargetNotNamed, ReviewFindingTier.MustAnswer, "target:vm1", "vm1", true, null, null),
            new(7, ReviewSide.Requester, false, 0, ReviewFindingCodes.ParameterNotFromRequester, ReviewFindingTier.Informational, "sku", "B1", false, null, null),
        ]));
        using var context = CreateContext();

        var page = RenderApproverView(context);

        var panel = page.WaitForElement(ApproverCheck);
        Assert.AreEqual("3 must answer · 1 for information", Text(page, TestIds.RequestApproverCheckCounts));
        var findings = page.FindAll(ApproverFinding);
        Assert.AreEqual("5|6|9|7", string.Join('|', findings.Select(f => f.GetAttribute("data-finding"))));
        var answer = Assert.ContainsSingle(page.FindAll($"[data-testid={TestIds.RequestApproverCheckAnswer}]"));
        Assert.AreEqual($"Written by the requester: {HostileAnswer}", answer.TextContent.Trim());
        Assert.IsEmpty(panel.QuerySelectorAll("b, i"), "The requester's answer and the draft's value are text, never markup.");
        Assert.Contains("Found after submission; the requester did not answer", findings[1].TextContent);
        Assert.Contains("Approver side · reviewer 2 · Reviewer 3 disagreed", findings[2].TextContent);
        Assert.Contains("Requester side · platform check", findings[0].TextContent);
        Assert.AreEqual(
            "Requester side: reviewer 1 ran, reviewer 2 ran, reviewer 3 not needed|Found after submission: reviewer 1 ran, reviewer 2 ran, reviewer 3 not needed|Approver side: reviewer 1 ran, reviewer 2 ran, reviewer 3 failed",
            string.Join('|', page.FindAll($"[data-testid={TestIds.RequestApproverCheckOutcome}]").Select(o => o.TextContent.Trim())));
    }

    [TestMethod]
    public void WhenTheRequestersReviewersDidNotRunTheApproverIsToldToReviewWithoutThem()
    {
        Runner.Answer<ApproverCheckViews, ApproverCheckDto?>(ApproverView([], didNotRun: true));
        using var context = CreateContext();

        var page = RenderApproverView(context);

        page.WaitForElement(ApproverCheck);
        Assert.AreEqual(
            "The requester's AI check did not run on this version: review the request without it.",
            Text(page, TestIds.RequestApproverCheckUnavailable));
    }

    [TestMethod]
    public void WhenTheRequestersChecksHitTheConversationsLimitTheApproverIsToldThatAndNotThatTheyDidNotRun()
    {
        Runner.Answer<ApproverCheckViews, ApproverCheckDto?>(ApproverView([], capReached: true));
        using var context = CreateContext();

        var page = RenderApproverView(context);

        page.WaitForElement(ApproverCheck);
        Assert.AreEqual(
            "AI check limit reached for this conversation: review the request without the requester's reviewers.",
            Text(page, TestIds.RequestApproverCheckUnavailable));
    }

    [TestMethod]
    public void ARunningApproverSideCheckSaysSoAndIsReadAgainWhenTheRequestersConversationChanges()
    {
        var finished = 0;
        Runner.AnswerWith<ApproverCheckViews, ApproverCheckDto?>(() => Task.FromResult<ApproverCheckDto?>(
            Volatile.Read(ref finished) == 0 ? ApproverView([], running: true) : ApproverView([])));
        using var context = CreateContext();
        var page = RenderApproverView(context);
        page.WaitForElement($"[data-testid={TestIds.RequestApproverCheckRunning}]");

        Volatile.Write(ref finished, 1);
        ChatEvents.Publish(CheckConversation);

        page.WaitForAssertion(() => Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestApproverCheckRunning}]")));
        Assert.AreEqual(0, ChatEvents.SubscriberCount, "A finished check stops listening.");
    }

    [TestMethod]
    public void AnApproverCheckThatCannotBeReadSaysSo()
    {
        Runner.Fail<ApproverCheckViews, ApproverCheckDto?>(new InvalidOperationException("SQL unreachable"));
        using var context = CreateContext();

        var page = RenderApproverView(context);

        Assert.AreEqual("The AI check couldn't be read. Reload the page to try again.", page.WaitForElement($"[data-testid={TestIds.RequestCheckError}]").TextContent.Trim());
        Assert.IsEmpty(page.FindAll(ApproverCheck));
    }

    [TestMethod]
    public void TheRequesterOfASubmittedAssistantDraftNeverReadsTheApproverView()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, origin: ChangeRequestOrigin.Assistant));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsFalse(Runner.WasCalled<ApproverCheckViews, ApproverCheckDto?>());
        Assert.IsEmpty(page.FindAll(ApproverCheck));
    }

    private IRenderedComponent<Bunit.Rendering.ContainerFragment> RenderApproverView(BunitContext context)
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(origin: ChangeRequestOrigin.Assistant));
        Runner.Answer<SubmitCheckViews, SubmitCheckStarted?>(null);
        return RenderDetail(context);
    }

    private static ApproverCheckDto ApproverView(IReadOnlyList<ApproverFindingDto> findings, bool didNotRun = false, bool running = false, bool capReached = false)
    {
        StepEnd[] ran = [new(0, ReviewStepOutcome.Ran, null), new(1, ReviewStepOutcome.Ran, null), new(2, ReviewStepOutcome.Ran, null), new(3, ReviewStepOutcome.NotNeeded, null)];
        return new(
            1,
            findings,
            [
                new(ReviewSide.Requester, false, true, ran),
                new(ReviewSide.Requester, true, true, ran),
                new(ReviewSide.Approver, false, !running, running ? ran[..2] : [.. ran[..3], new(3, ReviewStepOutcome.Failed, "agent.review_output_missing")]),
            ],
            didNotRun,
            capReached,
            [CheckConversation]);
    }
}
