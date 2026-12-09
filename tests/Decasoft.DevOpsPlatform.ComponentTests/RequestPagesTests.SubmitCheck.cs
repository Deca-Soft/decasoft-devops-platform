using Bunit;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// DOP-164 part E: Submit on an assistant's draft runs the submit check first, and the requester answers its findings (docs/23 §13).
public sealed partial class RequestPagesTests
{
    private const int CheckConversation = 41;
    private const int CheckChain = 12;
    private const string Check = $"[data-testid={TestIds.RequestCheck}]";
    private const string Submit = $"[data-testid={TestIds.RequestSubmit}]";
    private const string CheckFinding = $"[data-testid={TestIds.RequestCheckFinding}]";

    [TestMethod]
    [DataRow(true, ChangeRequestOrigin.Assistant, 1)]
    [DataRow(false, ChangeRequestOrigin.Assistant, 0)]
    [DataRow(true, ChangeRequestOrigin.Form, 0)]
    public void AnApproverOpeningASubmittedAssistantDraftStartsTheApproverSideReview(bool decides, ChangeRequestOrigin origin, int starts)
    {
        Decides(decides);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(origin: origin));
        Runner.Answer<SubmitCheckViews, SubmitCheckStarted?>(new SubmitCheckStarted(9, 1, Started: true));
        Runner.Answer<ApproverCheckViews, ApproverCheckDto?>(null);
        using var context = CreateContext();

        RenderDetail(context);

        Assert.HasCount(starts, Runner.CallsTo<SubmitCheckViews, SubmitCheckStarted?>());
    }

    [TestMethod]
    public void SubmitOnAnAssistantsDraftStartsTheCheckInsteadOfSubmittingAndSaysTheDraftIsBeingChecked()
    {
        var reads = 0;
        Runner.AnswerWith<SubmitCheckViews, SubmitCheckDto>(() => Task.FromResult(Interlocked.Increment(ref reads) == 1 ? CheckView(SubmitCheckState.NotStarted) : CheckView(SubmitCheckState.Running)));
        Runner.Answer<SubmitCheckViews, SubmitCheckStarted>(new SubmitCheckStarted(CheckChain, 1, Started: true));
        using var context = CreateContext();
        var page = RenderAssistantDraft(context);

        page.WaitForElement(Submit).Click();
        WaitForTheDispatcher(page);

        var start = Assert.ContainsSingle(Runner.CallsTo<SubmitCheckViews, SubmitCheckStarted>());
        Assert.Contains(RequestId, start.Captured.OfType<StartSubmitCheckCommand>().Select(c => c.ChangeRequestId));
        Assert.IsEmpty(Runner.CommandsRunOn<ChangeRequestDrafts>(), "Nothing is submitted before the check has run.");
        Assert.AreEqual("Checking the draft against what you asked…", page.Find($"[data-testid={TestIds.RequestCheckRunning}]").TextContent.Trim());
        Assert.IsTrue(page.Find(Submit).HasAttribute("disabled"), "Submit waits for the check.");
    }

    [TestMethod]
    public void EachFindingShowsItsValueAsPlainTextAndLinksToTheMessageInTheRequestersConversation()
    {
        var conversation = Guid.NewGuid();
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Finished, findings:
        [
            Finding(1, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "tags") with { Value = "<i>CC-1042</i>", MessageSequence = 7 },
            Finding(2, ReviewFindingCodes.TargetNotNamed, ReviewFindingTier.MustAnswer, "target:3") with { Value = "billing-web" },
        ]) with { ConversationPublicId = conversation });
        using var context = CreateContext();

        var page = RenderAssistantDraft(context);

        var findings = page.WaitForElements(CheckFinding);
        Assert.AreEqual("<i>CC-1042</i>|billing-web", string.Join('|', page.FindAll($"[data-testid={TestIds.RequestCheckFindingValue}]").Select(v => v.TextContent)));
        Assert.IsEmpty(page.Find(Check).QuerySelectorAll("i"), "A finding's value is never markup.");
        Assert.AreEqual($"/requests/new?conversation={conversation}#msg-7", Assert.ContainsSingle(findings[0].QuerySelectorAll($"[data-testid={TestIds.RequestCheckFindingLink}]")).GetAttribute("href"));
        Assert.IsEmpty(findings[1].QuerySelectorAll($"[data-testid={TestIds.RequestCheckFindingLink}]"), "A finding that cites no message has no link.");
    }

    [TestMethod]
    public void TheFindingsListMustAnswerFirstAsPlainTextAndSubmitStaysDisabledUntilTheyAreAnswered()
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Finished, findings:
        [
            Finding(1, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "<b>tags</b>", disputed: true),
            Finding(2, ReviewFindingCodes.ProductionEnvironment, ReviewFindingTier.MustAnswer, "environment"),
            Finding(3, ReviewFindingCodes.ParameterNotFromRequester, ReviewFindingTier.Informational, "sku"),
        ], needsAcknowledgement: true));
        using var context = CreateContext();

        var page = RenderAssistantDraft(context);

        var findings = page.WaitForElements(CheckFinding);
        Assert.HasCount(3, findings);
        Assert.Contains("<b>tags</b>", findings[0].TextContent);
        Assert.IsEmpty(page.Find(Check).QuerySelectorAll("b"), "A finding's field is never markup.");
        Assert.Contains("Reviewer 3 disagreed", findings[0].TextContent);
        Assert.HasCount(1, findings[0].QuerySelectorAll($"[data-testid={TestIds.RequestCheckConfirm}]"));
        Assert.IsEmpty(findings[1].QuerySelectorAll($"[data-testid={TestIds.RequestCheckConfirm}]"), "No typed reason answers a production finding.");
        Assert.HasCount(1, findings[1].QuerySelectorAll($"[data-testid={TestIds.RequestCheckYesProduction}]"));
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestCheckAcknowledge}]"));
        Assert.IsTrue(page.Find(Submit).HasAttribute("disabled"));
    }

    [TestMethod]
    public void ConfirmNeedsATypedReasonAndSendsItForTheFinding()
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Finished, findings: [Finding(7, ReviewFindingCodes.TargetNotNamed, ReviewFindingTier.MustAnswer, "name")]));
        Runner.Complete<SubmitCheckViews>();
        using var context = CreateContext();
        var page = RenderAssistantDraft(context);
        page.WaitForElement($"[data-testid={TestIds.RequestCheckConfirm}]").Click();

        FooterButton(page, "Confirm").Click();
        WaitForTheDispatcher(page);

        Assert.IsEmpty(Runner.CommandsRunOn<SubmitCheckViews>());
        Assert.Contains("Write why the value is right.", page.Find(Dialogs).TextContent);
        page.Find($"[data-testid={TestIds.RequestDialogReason}]").Input("I named it in the ticket.");
        FooterButton(page, "Confirm").Click();
        WaitForTheDispatcher(page);
        var command = Assert.ContainsSingle(Assert.ContainsSingle(Runner.CommandsRunOn<SubmitCheckViews>()).Captured.OfType<AnswerFindingCommand>());
        Assert.AreEqual($"{RequestId}|7|I named it in the ticket.|False", $"{command.ChangeRequestId}|{command.FindingId}|{command.Reason}|{command.YesProduction}");
        Assert.AreNotEqual(Guid.Empty, command.CommandKey);
    }

    [TestMethod]
    public void YesProductionAnswersAProductionFindingWithoutAReason()
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Finished, findings: [Finding(8, ReviewFindingCodes.ProductionTarget, ReviewFindingTier.MustAnswer, "target")]));
        Runner.Complete<SubmitCheckViews>();
        using var context = CreateContext();
        var page = RenderAssistantDraft(context);

        page.WaitForElement($"[data-testid={TestIds.RequestCheckYesProduction}]").Click();
        WaitForTheDispatcher(page);

        var command = Assert.ContainsSingle(Assert.ContainsSingle(Runner.CommandsRunOn<SubmitCheckViews>()).Captured.OfType<AnswerFindingCommand>());
        Assert.AreEqual("8|True|", $"{command.FindingId}|{command.YesProduction}|{command.Reason}");
    }

    [TestMethod]
    public void AcknowledgeAllAcknowledgesTheChainThePageShowed()
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Finished, findings: [Finding(3, ReviewFindingCodes.ParameterNotFromRequester, ReviewFindingTier.Informational, "sku")], needsAcknowledgement: true));
        Runner.Complete<SubmitCheckViews>();
        using var context = CreateContext();
        var page = RenderAssistantDraft(context);

        page.WaitForElement($"[data-testid={TestIds.RequestCheckAcknowledge}]").Click();
        WaitForTheDispatcher(page);

        var command = Assert.ContainsSingle(Assert.ContainsSingle(Runner.CommandsRunOn<SubmitCheckViews>()).Captured.OfType<AcknowledgeFindingsCommand>());
        Assert.AreEqual($"{RequestId}|{CheckChain}", $"{command.ChangeRequestId}|{command.ChainId}");
    }

    [TestMethod]
    public void AnsweredFindingsShowTheirAnswerAndACheckedDraftIsSubmitted()
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Finished, findings:
        [
            Finding(1, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "tags") with { AnswerKind = ReviewAnswerKind.Reason, AnswerReason = "<i>Mine.</i>", AnsweredOnVersion = 1 },
            Finding(2, ReviewFindingCodes.ProductionEnvironment, ReviewFindingTier.MustAnswer, "environment") with { AnswerKind = ReviewAnswerKind.ProductionConfirmed },
        ], canSubmit: true));
        Runner.Complete<ChangeRequestDrafts>();
        using var context = CreateContext();
        var page = RenderAssistantDraft(context);

        var findings = page.WaitForElements(CheckFinding);
        Assert.Contains("Confirmed: <i>Mine.</i> · answered on version 1", findings[0].TextContent);
        Assert.Contains("Confirmed: yes, production", findings[1].TextContent);
        Assert.IsEmpty(page.Find(Check).QuerySelectorAll($"i, [data-testid={TestIds.RequestCheckConfirm}], [data-testid={TestIds.RequestCheckYesProduction}]"));
        page.Find(Submit).Click();
        WaitForTheDispatcher(page);

        Assert.HasCount(1, Runner.CommandsRunOn<ChangeRequestDrafts>());
        Assert.IsFalse(Runner.WasCalled<SubmitCheckViews, SubmitCheckStarted>());
    }

    [TestMethod]
    [DataRow(false, false, TestIds.RequestCheckClean, "The draft matches what you asked.")]
    [DataRow(true, false, TestIds.RequestCheckUnavailable, "The AI check is unavailable. You can still submit; the approver will see that it did not run.")]
    [DataRow(false, true, TestIds.RequestCheckCapReached, "The AI check limit for this conversation is reached.")]
    public void AFinishedCheckWithoutFindingsSaysWhetherItRan(bool unavailable, bool capReached, string testId, string text)
    {
        IReadOnlyList<StepEnd> notRun = unavailable ? [new StepEnd(1, ReviewStepOutcome.Failed, null)] : capReached ? [new StepEnd(1, ReviewStepOutcome.CapReached, null)] : [];
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Finished, canSubmit: true) with { Unavailable = unavailable, CapReached = capReached, NotRun = notRun });
        using var context = CreateContext();

        var page = RenderAssistantDraft(context);

        Assert.AreEqual(text, page.WaitForElement($"[data-testid={testId}]").TextContent.Trim());
        Assert.HasCount(1, page.Find(Check).QuerySelectorAll(
            $"[data-testid={TestIds.RequestCheckClean}], [data-testid={TestIds.RequestCheckUnavailable}], [data-testid={TestIds.RequestCheckCapReached}]"), "An unchecked draft never reads as matching.");
        Assert.IsFalse(page.Find(Submit).HasAttribute("disabled"));
    }

    [TestMethod]
    public void TheChainsProgressOnItsConversationIsPushedToThePageWhileTheCheckRuns()
    {
        var reads = 0;
        Runner.AnswerWith<SubmitCheckViews, SubmitCheckDto>(() => Task.FromResult(Interlocked.Increment(ref reads) <= 2
            ? CheckView(SubmitCheckState.Running)
            : CheckView(SubmitCheckState.Finished, findings: [Finding(1, ReviewFindingCodes.TargetNotNamed, ReviewFindingTier.MustAnswer, "name")])));
        using var context = CreateContext();
        var page = RenderAssistantDraft(context);
        page.WaitForElement($"[data-testid={TestIds.RequestCheckRunning}]");
        var readsBefore = Volatile.Read(ref reads);

        ChatEvents.Publish(CheckConversation + 1);
        WaitForTheDispatcher(page);
        Assert.AreEqual(readsBefore, Volatile.Read(ref reads), "Another conversation's change reads nothing.");
        Interlocked.Exchange(ref reads, 2);
        ChatEvents.Publish(CheckConversation);

        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll(CheckFinding)));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestCheckRunning}]"));
        Assert.IsFalse(Runner.WasCalled<ChangeRequestViews, RequestFormDto>());
    }

    [TestMethod]
    public void ACheckThatCannotBeReadHidesSubmitAndSaysSo()
    {
        Runner.Fail<SubmitCheckViews, SubmitCheckDto>(new InvalidOperationException("SQL unreachable"));
        using var context = CreateContext();

        var page = RenderAssistantDraft(context);

        var error = page.WaitForElement($"[data-testid={TestIds.RequestCheckError}]");
        Assert.AreEqual("The AI check couldn't be read, so Submit for approval isn't shown. Reload the page to try again.", error.TextContent.Trim());
        Assert.IsEmpty(page.FindAll(Submit), "Without the check the page can't tell whether to start it or to submit.");
        Assert.IsEmpty(page.FindAll(Check));
    }

    [TestMethod]
    public async Task TheCheckStopsListeningWhenThePageCloses()
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Running));
        var context = CreateContext();
        var page = RenderAssistantDraft(context);
        page.WaitForElement($"[data-testid={TestIds.RequestCheckRunning}]");
        var whileOpen = ChatEvents.SubscriberCount;

        await context.DisposeAsync();

        Assert.AreEqual("1|0", $"{whileOpen}|{ChatEvents.SubscriberCount}");
    }

    private IRenderedComponent<Bunit.Rendering.ContainerFragment> RenderAssistantDraft(BunitContext context)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft, origin: ChangeRequestOrigin.Assistant));
        return RenderDetail(context);
    }

    private static SubmitCheckDto CheckView(
        SubmitCheckState state, IReadOnlyList<SubmitCheckFindingDto>? findings = null, bool needsAcknowledgement = false, bool canSubmit = false) =>
        new(state, state == SubmitCheckState.NotStarted ? null : CheckChain, 1, findings ?? [], needsAcknowledgement, false, false, [], canSubmit, [CheckConversation]);

    private static SubmitCheckFindingDto Finding(int id, string code, ReviewFindingTier tier, string field, bool disputed = false) =>
        new(id, Step: 0, code, tier, field, disputed, null, null, null);
}
