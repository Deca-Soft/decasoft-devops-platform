using Bunit;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// DOP-233: a disabled Submit says what the AI check still needs, and the check marks what is left.
public sealed partial class RequestPagesTests
{
    private const string SubmitCheckStatus = $"[data-testid={TestIds.RequestSubmitCheckStatus}]";
    private const string FindingMark = $"[data-testid={TestIds.RequestCheckFindingMark}]";

    [TestMethod]
    [DataRow(1, 1, 1, true, "Answer 1 finding and acknowledge 1 to submit.")]
    [DataRow(2, 0, 0, false, "Answer 2 findings to submit.")]
    [DataRow(0, 1, 2, true, "Acknowledge 2 findings to submit.")]
    [DataRow(1, 0, 2, false, "Answer 1 finding to submit.")]
    public void BesideADisabledSubmitTheActionBarNamesWhatTheCheckStillNeeds(int unanswered, int answered, int informational, bool needsAcknowledgement, string expected)
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Finished, Findings(unanswered, answered, informational), needsAcknowledgement));
        using var context = CreateContext();

        var page = RenderAssistantDraft(context);

        var status = page.WaitForElement($"[data-testid={TestIds.RequestActions}] {SubmitCheckStatus}");
        Assert.AreEqual(expected, status.TextContent.Trim());
        Assert.AreEqual("status", status.GetAttribute("role"));
        Assert.IsTrue(status.ClassList.Contains("attn"), "The needs-attention style paints its icon red.");
        Assert.IsNotNull(status.QuerySelector("svg"), "The warning icon.");
        Assert.IsTrue(page.Find(Submit).HasAttribute("disabled"));
    }

    [TestMethod]
    public void TheStatusLinksToTheAiCheckOnThisPage()
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Finished, Findings(1, 0, 0)));
        using var context = CreateContext();
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/requests/{RequestId}");

        var page = RenderAssistantDraft(context);

        var link = page.WaitForElement($"{SubmitCheckStatus} a");
        Assert.AreEqual($"requests/{RequestId}#request-ai-check", link.GetAttribute("href"));
        Assert.AreEqual(TestIds.RequestCheck, page.Find("#request-ai-check").GetAttribute("data-testid"));
    }

    [TestMethod]
    public void WhileTheCheckRunsOnlyTheActionBarAnnouncesIt()
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Running));
        using var context = CreateContext();

        var page = RenderAssistantDraft(context);

        page.WaitForElement($"[data-testid={TestIds.RequestCheckRunning}]");
        var announced = page.FindAll("[role=status]").Where(e => e.TextContent.Contains("Checking the draft", StringComparison.Ordinal)).ToList();
        Assert.AreEqual(TestIds.RequestSubmitCheckStatus, Assert.ContainsSingle(announced).GetAttribute("data-testid"));
    }

    [TestMethod]
    public void WhileTheCheckRunsTheStatusSaysSoWithoutAskingForAnything()
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Running));
        using var context = CreateContext();

        var page = RenderAssistantDraft(context);

        var status = page.WaitForElement(SubmitCheckStatus);
        Assert.AreEqual("Checking the draft against what you asked…", status.TextContent.Trim());
        Assert.IsFalse(status.ClassList.Contains("attn"));
        Assert.IsTrue(page.Find(Submit).HasAttribute("disabled"));
    }

    [TestMethod]
    [DataRow(SubmitCheckState.Finished, true)]
    [DataRow(SubmitCheckState.NotStarted, false)]
    public void AnOpenSubmitHasNoCheckStatusBesideIt(SubmitCheckState state, bool canSubmit)
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(state, Findings(0, 1, 1), canSubmit: canSubmit));
        using var context = CreateContext();

        var page = RenderAssistantDraft(context);

        Assert.IsFalse(page.WaitForElement(Submit).HasAttribute("disabled"));
        Assert.IsEmpty(page.FindAll(SubmitCheckStatus));
    }

    [TestMethod]
    public void EachFindingIsMarkedAsNeedingActionOrDoneAndTheHeadingCountsWhatIsLeft()
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Finished, Findings(1, 1, 1), needsAcknowledgement: true));
        using var context = CreateContext();

        var page = RenderAssistantDraft(context);

        page.WaitForElement(Check);
        Assert.AreEqual("Answer before you submit (1 left)", page.Find($"[data-testid={TestIds.RequestCheckMustAnswerTitle}]").TextContent.Trim());
        var marks = page.FindAll(FindingMark);
        Assert.AreEqual("Needs your answer|Answered|To acknowledge", string.Join('|', marks.Select(m => m.TextContent.Trim())));
        Assert.AreEqual("True|False|True", string.Join('|', marks.Select(m => m.ClassList.Contains("attn"))));
        Assert.IsTrue(marks.All(m => m.QuerySelector("svg") is not null), "Every mark carries an icon beside its word.");
    }

    [TestMethod]
    public void OnceEverythingIsAnsweredAndAcknowledgedTheFindingsAreMarkedDoneAndTheHeadingHasNoCount()
    {
        Runner.Answer<SubmitCheckViews, SubmitCheckDto>(CheckView(SubmitCheckState.Finished, Findings(0, 2, 1), canSubmit: true));
        using var context = CreateContext();

        var page = RenderAssistantDraft(context);

        page.WaitForElement(Check);
        Assert.AreEqual("Answer before you submit", page.Find($"[data-testid={TestIds.RequestCheckMustAnswerTitle}]").TextContent.Trim());
        Assert.AreEqual("Answered|Answered|Acknowledged", string.Join('|', page.FindAll(FindingMark).Select(m => m.TextContent.Trim())));
        Assert.IsEmpty(page.FindAll($"{FindingMark}.attn"));
    }

    private static List<SubmitCheckFindingDto> Findings(int unanswered, int answered, int informational) =>
    [
        .. Enumerable.Range(1, unanswered).Select(i => Finding(i, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, $"tags{i}")),
        .. Enumerable.Range(11, answered).Select(i => Finding(i, ReviewFindingCodes.ParameterNotFromRequester, ReviewFindingTier.MustAnswer, $"sku{i}") with
        {
            AnswerKind = ReviewAnswerKind.Reason, AnswerReason = "Agreed with the team.",
        }),
        .. Enumerable.Range(21, informational).Select(i => Finding(i, ReviewFindingCodes.SecuritySensitiveField, ReviewFindingTier.Informational, $"network{i}")),
    ];
}
