using System.Reflection;
using Bunit;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Decasoft.DevOpsPlatform.Web.UI.Requests;
using Microsoft.AspNetCore.Authorization;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// The Execution page (DOP-193): the requests grouped by status, the request page's own detail beside them with its run panel and
// run history, and a push that moves a request between groups with no reload.
public sealed partial class RequestPagesTests
{
    private static readonly RequestRunHistoryDto History = new(
        [
            new RunHistoryEntryDto(2, 1, Now, RequestActor.You, VerificationStatus.Verified),
            new RunHistoryEntryDto(1, 2, null, null, null),
            new RunHistoryEntryDto(1, 1, Now.AddHours(-1), RequestActor.Other, VerificationStatus.Differences),
        ],
        MoreThanListed: false);

    [TestMethod]
    public void EachRequestAppearsUnderTheGroupOfItsStatus()
    {
        Decides(false);
        Runner.Answer<ChangeRequestRuns, ExecutionListDto>(Groups(
            (ChangeRequestStatus.Approved, 11), (ChangeRequestStatus.Failed, 12), (ChangeRequestStatus.Run, 13), (ChangeRequestStatus.Run, 14), (ChangeRequestStatus.Verified, 15)));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved));
        using var context = CreateContext();

        var page = context.Render<Execution>();

        Assert.AreEqual("Ready to run|Failed|Run|Verified", string.Join('|', page.FindAll(".inbox-list h2").Select(h => h.TextContent.Trim())));
        Assert.AreEqual(
            "11|12|13,14|15",
            string.Join('|', new[] { TestIds.ExecutionReady, TestIds.ExecutionFailed, TestIds.ExecutionVerifying, TestIds.ExecutionVerified }
                .Select(group => string.Join(',', page.FindAll($"[data-testid={group}] a").Select(a => a.GetAttribute("href")!.Split('=')[^1])))));
        Assert.Contains("CR-13 · v1", page.Find($"[data-testid={TestIds.ExecutionVerifying}]").TextContent);
    }

    [TestMethod]
    public void WithNothingApprovedThePageSaysSoAndOpensNoRequest()
    {
        Runner.Answer<ChangeRequestRuns, ExecutionListDto>(Groups());
        using var context = CreateContext();

        var page = context.Render<Execution>();

        Assert.AreEqual("Nothing approved yet.", page.Find($"[data-testid={TestIds.ExecutionEmpty}]").TextContent.Trim());
        Assert.IsEmpty(page.FindAll(".inbox-list"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestHeader}]"));
    }

    [TestMethod]
    public void AnEmptyGroupIsNotShownAndAFullOneSaysItListsTheLatestChanged()
    {
        Decides(false);
        Runner.Answer<ChangeRequestRuns, ExecutionListDto>(new ExecutionListDto(
        [
            new ExecutionGroupDto(ChangeRequestStatus.Approved, [], MoreThanListed: false),
            new ExecutionGroupDto(ChangeRequestStatus.Failed, [], MoreThanListed: false),
            new ExecutionGroupDto(ChangeRequestStatus.Run, [], MoreThanListed: false),
            new ExecutionGroupDto(ChangeRequestStatus.Verified, [Item(ChangeRequestStatus.Verified, RequestId)], MoreThanListed: true),
        ]));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Verified));
        using var context = CreateContext();

        var page = context.Render<Execution>();

        Assert.AreEqual("Verified", Assert.ContainsSingle(page.FindAll(".inbox-list h2")).TextContent.Trim());
        Assert.AreEqual(
            $"Showing the {ChangeRequest.ListMaxCount} latest changed.",
            Assert.ContainsSingle(page.FindAll($"[data-testid={TestIds.ExecutionCapped}]")).TextContent.Trim());
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.ExecutionEmpty}]"));
    }

    [TestMethod]
    public void AnAttemptStillWaitingOnTheApprovedCurrentVersionSaysItWaitsToBeMarkedAsRun()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Approved, runHistory: new(
            [new RunHistoryEntryDto(1, 2, null, null, null, Waiting: true), new RunHistoryEntryDto(1, 1, Now, RequestActor.You, VerificationStatus.Differences)], MoreThanListed: false)));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var entry = page.FindAll($"[data-testid={TestIds.RequestRunHistoryEntry}]")[0];
        Assert.AreEqual("Version 1 · attempt 2 / Waiting to be marked as run / Not run yet", string.Join(" / ", entry.Children.Select(c => c.TextContent.Trim())));
    }

    [TestMethod]
    public void TheRunHistoryListsEveryAttemptOfEveryVersionWithItsCheck()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Verified, runHistory: History));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var entries = page.FindAll($"[data-testid={TestIds.RequestRunHistoryEntry}]").Select(e => string.Join(" / ", e.Children.Select(c => c.TextContent.Trim()))).ToList();
        Assert.HasCount(3, entries);
        Assert.StartsWith("Version 2 · attempt 1 / Marked as run by you", entries[0]);
        Assert.EndsWith("/ Verified", entries[0]);
        Assert.AreEqual("Version 1 · attempt 2 / Not marked as run / Not run", entries[1], "Version 2 replaced the attempt before it was run.");
        Assert.StartsWith("Version 1 · attempt 1 / Marked as run by an approver", entries[2]);
        Assert.EndsWith("/ Differences found", entries[2]);
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestRunHistoryCapped}]"));
    }

    [TestMethod]
    public void ARequestNeverRunShowsNoRunHistory()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Approved, mayMarkRun: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestRunHistory}]"));
    }

    [TestMethod]
    public void TheRequestPageShowsTheSameRunHistoryAsTheExecutionPage()
    {
        Decides(false);
        Runner.Answer<ChangeRequestRuns, ExecutionListDto>(Groups((ChangeRequestStatus.Verified, RequestId)));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Verified, runHistory: History));
        using var context = CreateContext();

        var execution = context.Render<Execution>();
        var request = context.Render<RequestPage>(parameters => parameters.Add(p => p.ChangeRequestId, RequestId));

        execution.WaitForElement($"[data-testid={TestIds.RequestRunHistory}]");
        request.WaitForElement($"[data-testid={TestIds.RequestRunHistory}]");
        string[] seen = ["Version 2 · attempt 1|Marked as run by you|Verified", "Version 1 · attempt 2|Not marked as run|Not run", "Version 1 · attempt 1|Marked as run by an approver|Differences found"];
        CollectionAssert.AreEqual(seen, HistoryLines(request), "On the request page.");
        CollectionAssert.AreEqual(seen, HistoryLines(execution), "On the Execution page.");
    }

    [TestMethod]
    [DataRow(true, ChangeRequestStatus.Approved, "Mark as run")]
    [DataRow(false, ChangeRequestStatus.Approved, "")]
    [DataRow(true, ChangeRequestStatus.Failed, "Retry|Verify again")]
    [DataRow(false, ChangeRequestStatus.Failed, "")]
    [DataRow(true, ChangeRequestStatus.Run, "Verify again")]
    [DataRow(true, ChangeRequestStatus.Verified, "")]
    public void TheExecutionPagesRunPanelOffersOnlyTheControlsTheReaderMayUse(bool mayMarkRun, ChangeRequestStatus status, string offered)
    {
        Decides(true);
        Runner.Answer<ChangeRequestRuns, ExecutionListDto>(Groups((status, RequestId)));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: false, status: status, mayMarkRun: mayMarkRun));
        using var context = CreateContext();

        var page = context.Render<Execution>();

        page.WaitForElement($"[data-testid={TestIds.RequestHeader}]");
        Assert.AreEqual(offered, string.Join('|', page.FindAll($"[data-testid={TestIds.RequestRun}] fluent-button").Select(b => b.TextContent.Trim())));
    }

    // A Viewer has no request scope and never reaches the page (AppRoleTests, RequestFlowTests); a Requester on a request of another
    // project member's is the reader with a scope who may run nothing.
    [TestMethod]
    public void AReaderWithARequestScopeWhoMayRunNothingSeesTheListsAndTheOpenRequestWithNoControl()
    {
        CollectionAssert.DoesNotContain(
            typeof(Execution).GetCustomAttribute<AuthorizeAttribute>()!.Roles!.Split(','), AppRoles.Viewer, "A Viewer is let in, though it sees no request.");
        Decides(false);
        Runner.Answer<ChangeRequestRuns, ExecutionListDto>(Groups((ChangeRequestStatus.Approved, RequestId), (ChangeRequestStatus.Failed, RequestId + 1)));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: false, status: ChangeRequestStatus.Approved, showsDeployment: false, mayMarkRun: false));
        using var context = CreateContext();

        var page = context.Render<Execution>();

        page.WaitForElement($"[data-testid={TestIds.RequestHeader}]");
        Assert.HasCount(2, page.FindAll($"[data-testid={TestIds.RequestListItem}]"));
        Assert.IsEmpty(page.FindAll("fluent-button"), "No command, run control or download is offered.");
    }

    [TestMethod]
    public void AnOpenExecutionPageMovesARequestToRunWhenAnotherPersonMarksItAsRun()
    {
        Decides(false);
        Runner.Answer<ChangeRequestRuns, ExecutionListDto>(Groups((ChangeRequestStatus.Approved, RequestId)));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved));
        using var context = CreateContext();
        var page = context.Render<Execution>();
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.ExecutionReady}] [data-testid={TestIds.RequestListItem}]"), "Arranged: the request waits to be run.");
        Runner.Answer<ChangeRequestRuns, ExecutionListDto>(Groups((ChangeRequestStatus.Run, RequestId)));
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Run));

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion + 1, Requester);

        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.ExecutionVerifying}] [data-testid={TestIds.RequestListItem}]")));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.ExecutionReady}]"));
        Assert.HasCount(2, Runner.CallsTo<ChangeRequestRuns, ExecutionListDto>());
        page.WaitForAssertion(() => Assert.AreEqual("Run", page.Find($"[data-testid={TestIds.RequestStatus}]").TextContent.Trim()));
    }

    [TestMethod]
    public void TheExecutionPageReadsNothingForAVersionItListsOrAFinishedPreview()
    {
        Decides(false);
        Runner.Answer<ChangeRequestRuns, ExecutionListDto>(Groups((ChangeRequestStatus.Approved, RequestId)));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved));
        using var context = CreateContext();
        var page = context.Render<Execution>();

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion, Requester);
        RequestEvents.PublishPreviewFinished(RequestId + 1);
        WaitForTheDispatcher(page);
        var ignored = Runner.CallsTo<ChangeRequestRuns, ExecutionListDto>().Count;
        RequestEvents.PublishRequestChanged(RequestId + 1, 1, OtherRequester);
        WaitForTheDispatcher(page);

        Assert.AreEqual(1, ignored);
        page.WaitForAssertion(() => Assert.HasCount(2, Runner.CallsTo<ChangeRequestRuns, ExecutionListDto>(), "A request not listed is read: it may have entered a group."));
    }

    [TestMethod]
    public void TheExecutionPageOffersTheRunControlsTheRequestPageOffers()
    {
        Decides(false);
        Runner.Answer<ChangeRequestRuns, ExecutionListDto>(Groups((ChangeRequestStatus.Approved, RequestId)));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Approved, mayMarkRun: true));
        using var context = CreateContext();

        var execution = context.Render<Execution>();
        var request = context.Render<RequestPage>(parameters => parameters.Add(p => p.ChangeRequestId, RequestId));

        execution.WaitForElement($"[data-testid={TestIds.RequestMarkRun}]");
        request.WaitForElement($"[data-testid={TestIds.RequestMarkRun}]");
        Assert.AreEqual("Mark as run", RunControls(request), "On the request page.");
        Assert.AreEqual("Mark as run", RunControls(execution), "On the Execution page.");
    }

    private static ExecutionListDto Groups(params (ChangeRequestStatus Status, int ChangeRequestId)[] requests) =>
        new([.. ChangeRequestRuns.ExecutionStatuses.Select(status => new ExecutionGroupDto(
            status, [.. requests.Where(r => r.Status == status).Select(r => Item(r.Status, r.ChangeRequestId))], MoreThanListed: false))]);

    private static ExecutionItemDto Item(ChangeRequestStatus status, int changeRequestId) =>
        new(Page().Request.Summary with { ChangeRequestId = changeRequestId, Status = status }, Now);

    private static string RunControls<TPage>(IRenderedComponent<TPage> page) where TPage : Microsoft.AspNetCore.Components.IComponent =>
        string.Join('|', page.FindAll($"[data-testid={TestIds.RequestRun}] fluent-button").Select(b => b.TextContent.Trim()));

    // Each entry's title, who marked it and its badge; the local time beside the mark is left out.
    private static string[] HistoryLines<TPage>(IRenderedComponent<TPage> page) where TPage : Microsoft.AspNetCore.Components.IComponent =>
        [.. page.FindAll($"[data-testid={TestIds.RequestRunHistoryEntry}]").Select(entry => string.Join('|',
            entry.QuerySelector(".run-title")!.TextContent.Trim(), entry.QuerySelector(".run-marked")!.ChildNodes[0].TextContent.Trim(), entry.QuerySelector("fluent-badge")!.TextContent.Trim()))];
}
