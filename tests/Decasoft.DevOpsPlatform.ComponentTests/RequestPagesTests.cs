using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using Bunit.Rendering;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Decasoft.DevOpsPlatform.Web.UI.Requests;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.ComponentTests;

[TestClass]
public sealed partial class RequestPagesTests : ComponentTest
{
    private const int RequestId = 5;
    private const int RequestVersion = 3;
    private const int Requester = 7;
    private const int OtherRequester = 8;
    private const int Approver = 9;
    private const string Dialogs = $"[data-testid={TestIds.RequestDialog}]";
    private static readonly string LatestHash = new('b', 64);
    private static readonly Guid Subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    [TestMethod]
    public void AHostileResourceIdRendersAsTextWithItsHiddenCharactersWrittenOut()
    {
        const string hostile = "/subscriptions/x/resourceGroups/rg/providers/<script>alert(1)</script><b>bold</b>\u202Egnp.exe\u200B<img src=x onerror=alert(2)>";
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(changes: [new PreviewChangeDto(PreviewChangeKind.Create, hostile)]));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var changes = page.Find($"[data-testid={TestIds.RequestChanges}]");
        Assert.IsEmpty(changes.QuerySelectorAll("script, b, img"), "Azure text must never become markup.");
        var shown = changes.QuerySelector(".resource-id")!.TextContent;
        Assert.Contains("<script>alert(1)</script><b>bold</b>", shown);
        Assert.Contains("[U+202E]gnp.exe[U+200B]<img src=x onerror=alert(2)>", shown);
        Assert.DoesNotContain("\u202E", shown);
        Assert.DoesNotContain("\u200B", shown);
    }

    [TestMethod]
    public void TheRequesterNeverSeesApproveOrRejectOnTheirOwnRequestEvenWithAnApproverRole()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestApprove}], [data-testid={TestIds.RequestReject}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestNoAiCheck}]"), "The requester filled the form in; the note is for the approver.");
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestCancel}]"));
    }

    [TestMethod]
    [DataRow(true, false, true)]
    [DataRow(false, false, false)]
    [DataRow(true, true, false)]
    public void ApproveAndRejectShowOnlyToAnotherPersonWhoseRolesDecideAndWhoHasNotApprovedTheVersion(bool decides, bool approvedLatest, bool shown)
    {
        Decides(decides);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(approvedLatest: approvedLatest));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.HasCount(shown ? 2 : 0, page.FindAll($"[data-testid={TestIds.RequestApprove}], [data-testid={TestIds.RequestReject}]"));
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestNoAiCheck}]"));
    }

    [TestMethod]
    public void AnApproverOfARequestDraftedWithTheAssistantReadsThatNoAiCheckRanOnIt()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(origin: ChangeRequestOrigin.Assistant));
        Runner.Answer<SubmitCheckViews, SubmitCheckStarted?>(null);
        Runner.Answer<ApproverCheckViews, ApproverCheckDto?>(null);
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual(
            "Drafted with the assistant: no AI check ran on it. Review the parameters and the preview yourself.",
            page.Find($"[data-testid={TestIds.RequestNoAiCheck}]").TextContent.Trim());
    }

    [TestMethod]
    public void ASupersededVersionIsMarkedAndThePageSaysItsApprovalNoLongerApplies()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(superseded: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var versions = page.FindAll($"[data-testid={TestIds.RequestVersions}] li").Select(v => v.TextContent.Trim()).ToList();
        Assert.AreEqual("v1 · superseded|v2 · current", string.Join('|', versions));
        Assert.AreEqual(
            "Version 1 was approved, then replaced by version 2: that approval no longer applies.",
            page.Find($"[data-testid={TestIds.RequestSuperseded}]").TextContent.Trim());
    }

    [TestMethod]
    public void AProductionRequestWithOneApprovalSaysOneOfTwo()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(production: true, awaitingSecond: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("1 of 2 approvals", page.Find($"[data-testid={TestIds.RequestStatus}]").TextContent.Trim());
        Assert.StartsWith("Production change: 1 of 2 approvals.", page.Find($"[data-testid={TestIds.RequestApprovals}]").TextContent.Trim());
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestProduction}]"));
    }

    [TestMethod]
    public void RejectWithoutAReasonRunsNothingAndRejectWithOneSendsIt()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        Runner.Complete<ChangeRequestApprovals>();
        using var context = CreateContext();
        var page = RenderDetail(context);
        page.Find($"[data-testid={TestIds.RequestReject}]").Click();

        FooterButton(page, "Reject request").Click();
        WaitForTheDispatcher(page);

        Assert.IsEmpty(Runner.CommandsRunOn<ChangeRequestApprovals>());
        Assert.Contains("Write a reason for the requester.", page.Find(Dialogs).TextContent);
        page.Find($"[data-testid={TestIds.RequestDialogReason}]").Input("Use Standard_ZRS in production.");
        FooterButton(page, "Reject request").Click();
        WaitForTheDispatcher(page);
        var call = Assert.ContainsSingle(Runner.CommandsRunOn<ChangeRequestApprovals>());
        Assert.Contains("Use Standard_ZRS in production.", call.Captured.OfType<string>());
        Assert.Contains(LatestHash, call.Captured.OfType<string>());
        Assert.Contains(RequestVersion, call.Captured.OfType<int>());
        Assert.IsEmpty(page.FindAll(Dialogs));
    }

    [TestMethod]
    public void ANewVersionRefusedForAStaleExpectedVersionTellsTheReaderToReload()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft));
        Runner.Fail<ChangeRequestDrafts, int>(new DomainException(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The request changed."));
        using var context = CreateContext();
        var page = RenderDetail(context);
        page.Find($"[data-testid={TestIds.RequestEditParameters}]").Click();

        page.WaitForElement($"[data-testid={TestIds.RequestSaveVersion}]").Click();
        WaitForTheDispatcher(page);

        var stale = page.Find($"[data-testid={TestIds.RequestStale}]");
        Assert.StartsWith(DomainErrorTranslator.ChangedElsewhere, stale.TextContent.Trim());
        Assert.HasCount(1, stale.QuerySelectorAll($"[data-testid={TestIds.RequestReload}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestError}]"));
        Assert.IsFalse(Runner.WasCalled<RequestPreviews, int>(), "A refused version is never previewed.");
    }

    [TestMethod]
    public void AnotherMembersViewSaysWhoSeesTheDetailsAndOffersNoDownload()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(showsDeployment: false));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestDownload}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestChanges}]"));
        Assert.Contains("Only the requester and the approvers see this request's scripts.", page.Find($"[data-testid={TestIds.RequestScripts}]").TextContent);
    }

    [TestMethod]
    public void DownloadOnAnApprovedRequestPreparesTheApprovedVersionThenFetchesTheZipWithItsToken()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Approved));
        Runner.Answer<ChangeRequestDownloads, string>("dG9rZW4");
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find($"[data-testid={TestIds.RequestDownload}]").Click();
        WaitForTheDispatcher(page);

        var prepared = Assert.ContainsSingle(Runner.CallsTo<ChangeRequestDownloads, string>());
        Assert.AreEqual($"{RequestId}|1|{LatestHash}", $"{prepared.Captured.OfType<int>().First()}|{prepared.Captured.OfType<int>().Last()}|{prepared.Captured.OfType<string>().Single()}");
        Assert.EndsWith($"/requests/{RequestId}/download?token=dG9rZW4", context.Services.GetRequiredService<NavigationManager>().Uri);
    }

    [TestMethod]
    public void ARefusedDownloadSaysWhyAndFetchesNothing()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Approved));
        Runner.Fail<ChangeRequestDownloads, string>(new DomainException(ChangeRequestErrorCodes.ScriptsChanged, DomainErrorKind.Conflict, "The scripts changed."));
        using var context = CreateContext();
        var page = RenderDetail(context);
        var before = context.Services.GetRequiredService<NavigationManager>().Uri;

        page.Find($"[data-testid={TestIds.RequestDownload}]").Click();
        WaitForTheDispatcher(page);

        Assert.AreEqual(DomainErrorTranslator.Describe(ChangeRequestErrorCodes.ScriptsChanged), page.Find($"[data-testid={TestIds.RequestError}]").TextContent.Trim());
        Assert.AreEqual(before, context.Services.GetRequiredService<NavigationManager>().Uri);
    }

    [TestMethod]
    public void ThePageReadsItsRequestAgainWhenThisProcessSaysItChangedOrItsPreviewFinished()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        using var context = CreateContext();
        var page = RenderDetail(context);
        int Reads() => Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>().Count;
        var afterTheLoad = Reads();

        RequestEvents.PublishRequestChanged(RequestId + 1, RequestVersion + 1, OtherRequester);
        RequestEvents.PublishRequestChanged(RequestId, RequestVersion, Requester);
        WaitForTheDispatcher(page);
        var ignored = Reads();
        RequestEvents.PublishRequestChanged(RequestId, RequestVersion + 1, Requester);
        WaitForTheDispatcher(page);
        var afterAChange = Reads();
        RequestEvents.PublishPreviewFinished(RequestId);
        WaitForTheDispatcher(page);

        Assert.AreEqual(afterTheLoad, ignored, "Another request's change, and a version the page already shows, read nothing.");
        Assert.AreEqual($"{afterTheLoad + 1}|{afterTheLoad + 2}", $"{afterAChange}|{Reads()}");
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestHeader}]"));
    }

    [TestMethod]
    public void AChangeHeardUnderAnOpenDialogOffersTheReloadInsteadOfReadingUnderIt()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        using var context = CreateContext();
        var page = RenderDetail(context);
        page.Find($"[data-testid={TestIds.RequestApprove}]").Click();
        page.WaitForElement(Dialogs);
        var reads = Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>().Count;

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion + 1, Requester);
        WaitForTheDispatcher(page);

        Assert.HasCount(reads, Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>());
        Assert.StartsWith(DomainErrorTranslator.ChangedElsewhere, page.Find($"[data-testid={TestIds.RequestStale}]").TextContent.Trim());
        Assert.HasCount(1, page.FindAll(Dialogs));
    }

    [TestMethod]
    public void TheRequestersPendingPreviewIsCheckedEvery30SecondsAndThePageReadOnceItFinished()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft, previewStatus: PreviewRunStatus.Running));
        var stillRunning = Page(isMine: true, status: ChangeRequestStatus.Draft, previewStatus: PreviewRunStatus.Running).LatestPreview!;
        Runner.Answer<RequestPreviews, PreviewRunDto>(stillRunning);
        using var context = CreateContext();
        var page = RenderDetail(context);
        var time = (FakeTimeProvider)context.Services.GetRequiredService<TimeProvider>();
        int Reads() => Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>().Count;
        var afterTheLoad = Reads();

        time.Advance(TimeSpan.FromSeconds(29));
        WaitForTheDispatcher(page);
        var checksBefore30Seconds = Runner.CallsTo<RequestPreviews, PreviewRunDto>().Count;
        time.Advance(TimeSpan.FromSeconds(1));
        WaitForTheDispatcher(page);
        var readsWhileRunning = Reads();
        Runner.Answer<RequestPreviews, PreviewRunDto>(stillRunning with { Status = PreviewRunStatus.Succeeded });
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft));
        time.Advance(TimeSpan.FromSeconds(30));
        WaitForTheDispatcher(page);
        var readsOnceFinished = Reads();
        time.Advance(TimeSpan.FromMinutes(5));
        WaitForTheDispatcher(page);

        Assert.AreEqual(0, checksBefore30Seconds);
        Assert.AreEqual($"{afterTheLoad}|{afterTheLoad + 1}", $"{readsWhileRunning}|{readsOnceFinished}");
        Assert.HasCount(2, Runner.CallsTo<RequestPreviews, PreviewRunDto>(), "The checks stop once the preview finished.");
    }

    [TestMethod]
    public void TheChecksOfAPendingPreviewStopAtItsExpiryWithOneLastRead()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft, previewStatus: PreviewRunStatus.Queued));
        Runner.Answer<RequestPreviews, PreviewRunDto>(Page(isMine: true, status: ChangeRequestStatus.Draft, previewStatus: PreviewRunStatus.Queued).LatestPreview!);
        using var context = CreateContext();
        var page = RenderDetail(context);
        var time = (FakeTimeProvider)context.Services.GetRequiredService<TimeProvider>();

        for (var tick = 0; tick < 30; tick++)
        {
            time.Advance(TimeSpan.FromSeconds(30));
            WaitForTheDispatcher(page);
        }

        var checks = Runner.CallsTo<RequestPreviews, PreviewRunDto>().Count;
        var reads = Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>().Count;
        time.Advance(TimeSpan.FromMinutes(10));
        WaitForTheDispatcher(page);

        Assert.AreEqual(29, checks, "One check each 30 seconds before the expiry; the one at the expiry reads the page instead.");
        Assert.HasCount(checks, Runner.CallsTo<RequestPreviews, PreviewRunDto>());
        Assert.HasCount(reads, Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>());
    }

    [TestMethod]
    public void AListItemWhoseEnvironmentCanNotBeReadSaysSoAndClaimsNeitherProductionNorNot()
    {
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto(Requester, [Page(production: true).Request.Summary], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(new RequestListNamesDto([], [Blueprint()]));
        using var context = CreateContext();

        var page = context.Render<MyRequests>();

        var item = page.Find($"[data-testid={TestIds.RequestListItem}]");
        Assert.Contains("billing · environment unavailable", item.TextContent);
        Assert.DoesNotContain("Production", item.TextContent);
        var asked = Assert.ContainsSingle(Runner.CallsTo<ChangeRequestViews, RequestListNamesDto>()).Captured.OfType<IReadOnlyCollection<int>>().Single();
        Assert.AreEqual(2, Assert.ContainsSingle(asked), "Only the listed requests' environments are named.");
    }

    [TestMethod]
    public void AnUnknownOrHiddenRequestSaysSoWithoutDetails()
    {
        Decides(true);
        Runner.Fail<ChangeRequestViews, ChangeRequestPageDto>(new DomainException(ChangeRequestErrorCodes.NotFound, DomainErrorKind.NotFound, "No request."));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("status", page.Find($"[data-testid={TestIds.RequestNotFound}]").GetAttribute("role"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestHeader}]"));
    }

    [TestMethod]
    public void ARequestThatFailsToLoadShowsTheErrorBarWithoutItsCause()
    {
        Decides(true);
        Runner.Fail<ChangeRequestViews, ChangeRequestPageDto>(new TimeoutException("Server=sql-test; the database did not answer."));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("The request couldn't be loaded. Try again in a moment.", page.Find($"[data-testid={TestIds.RequestError}]").TextContent.Trim());
        Assert.DoesNotContain("Server=", page.Markup);
    }

    [TestMethod]
    public void WhileTheRequestLoadsThePageSaysSo()
    {
        Decides(true);
        var never = new TaskCompletionSource<ChangeRequestPageDto>();
        Runner.AnswerWith<ChangeRequestViews, ChangeRequestPageDto>(() => never.Task);
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("status", page.Find($"[data-testid={TestIds.RequestLoading}]").GetAttribute("role"));
        never.SetCanceled();
    }

    [TestMethod]
    public void WithNoRequestsMyRequestsSaysHowToStartOne()
    {
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto(Requester, [], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();

        var page = context.Render<MyRequests>();

        Assert.AreEqual("No requests yet", page.Find($"[data-testid={TestIds.MyRequestsEmpty}] h2").TextContent);
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.MyRequestsList}]"));
    }

    [TestMethod]
    public void MyRequestsListsEachRequestWithItsProjectEnvironmentAndStatus()
    {
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto(Requester, [Page(production: true, awaitingSecond: true).Request.Summary], MoreThanListed: true));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names(production: true));
        using var context = CreateContext();

        var page = context.Render<MyRequests>();

        var item = page.Find($"[data-testid={TestIds.RequestListItem}]");
        Assert.AreEqual($"/requests/{RequestId}", item.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Storage account (private) stbilling01", item.TextContent);
        Assert.Contains("Billing · dev", item.TextContent);
        Assert.Contains("1 of 2 approvals", item.TextContent);
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.MyRequestsCapped}]"));
    }

    [TestMethod]
    public void MyRequestsThatFailToLoadShowTheErrorAndNoEmptyState()
    {
        Runner.Fail<ChangeRequestDrafts, ChangeRequestListDto>(new TimeoutException("Server=sql-test"));
        using var context = CreateContext();

        var page = context.Render<MyRequests>();

        Assert.AreEqual("Your requests couldn't be loaded. Try again in a moment.", page.Find($"[data-testid={TestIds.MyRequestsError}]").TextContent.Trim());
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.MyRequestsEmpty}]"));
    }

    [TestMethod]
    public void WithNothingToDecideTheInboxSaysSoAndOpensNoRequest()
    {
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();

        var page = context.Render<Approvals>();

        Assert.AreEqual("Nothing waits for your decision.", page.Find($"[data-testid={TestIds.ApprovalsEmpty}]").TextContent.Trim());
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestHeader}]"));
    }

    [TestMethod]
    public void MyRequestsShowsAChangeToOneOfItsRequestsWithoutAReload()
    {
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto(Requester, [Page().Request.Summary], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();
        var page = context.Render<MyRequests>();
        Assert.Contains("Awaiting approval", page.Find($"[data-testid={TestIds.RequestListItem}]").TextContent, "Arranged: the request waits for a decision.");
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto(Requester, [Page(status: ChangeRequestStatus.Approved).Request.Summary with { Version = RequestVersion + 1 }], MoreThanListed: false));

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion + 1, Requester);

        page.WaitForAssertion(() => Assert.Contains("Approved", page.Find($"[data-testid={TestIds.RequestListItem}]").TextContent));
        Assert.HasCount(2, Runner.CallsTo<ChangeRequestDrafts, ChangeRequestListDto>());
    }

    // The list is its reader's newest requests by id, so another person's change never brings one into it; and it shows no preview.
    [TestMethod]
    public void MyRequestsReadsNothingForAnotherRequestAVersionItShowsOrAFinishedPreview()
    {
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto(Requester, [Page().Request.Summary], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();
        var page = context.Render<MyRequests>();

        RequestEvents.PublishRequestChanged(RequestId + 1, RequestVersion + 1, OtherRequester);
        RequestEvents.PublishRequestChanged(RequestId, RequestVersion, Requester);
        RequestEvents.PublishPreviewFinished(RequestId);
        WaitForTheDispatcher(page);
        var ignored = Runner.CallsTo<ChangeRequestDrafts, ChangeRequestListDto>().Count;
        RequestEvents.PublishRequestChanged(RequestId, RequestVersion + 1, Requester);
        WaitForTheDispatcher(page);

        Assert.AreEqual(1, ignored);
        Assert.HasCount(2, Runner.CallsTo<ChangeRequestDrafts, ChangeRequestListDto>(), "A change to a listed request, sent the same way, is read: the events above were heard.");
    }

    [TestMethod]
    public void MyRequestsShowsTheReadersOwnNewRequestWithoutAReload()
    {
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(Listing(listed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();
        var page = context.Render<MyRequests>();
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.MyRequestsEmpty}]"), "Arranged: no requests yet.");
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(Listing());

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion, Requester);

        page.WaitForAssertion(() => Assert.AreEqual($"/requests/{RequestId}", page.Find($"[data-testid={TestIds.RequestListItem}] a").GetAttribute("href")));
        Assert.HasCount(2, Runner.CallsTo<ChangeRequestDrafts, ChangeRequestListDto>());
    }

    [TestMethod]
    public void TheInboxShowsANewlySubmittedRequestByReadingItsListAgain()
    {
        Decides(true);
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        using var context = CreateContext();
        var page = context.Render<Approvals>();
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.ApprovalsEmpty}]"), "Arranged: nothing waits.");
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [Page().Request.Summary], MoreThanListed: false));

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion, Requester);

        page.WaitForAssertion(() => Assert.AreEqual($"/approvals?request={RequestId}", page.Find($"[data-testid={TestIds.RequestListItem}] a").GetAttribute("href")));
        Assert.HasCount(2, Runner.CallsTo<ChangeRequestApprovals, ChangeRequestListDto>());
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.ApprovalsEmpty}]"));
    }

    [TestMethod]
    public void ARequestDecidedElsewhereLeavesTheInboxListButStaysOpenBesideIt()
    {
        Decides(true);
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [Page().Request.Summary], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        using var context = CreateContext();
        var page = context.Render<Approvals>();
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestHeader}]"), "Arranged: the oldest request is open beside the list.");
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved));

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion + 1, Requester);

        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.ApprovalsEmpty}]")));
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestHeader}]"));
        Assert.AreEqual("Approved", page.Find($"[data-testid={TestIds.RequestStatus}]").TextContent.Trim());
    }

    [TestMethod]
    public void TheInboxReadsNothingForAVersionItShowsOrAFinishedPreview()
    {
        Decides(true);
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [Page().Request.Summary], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        using var context = CreateContext();
        var page = context.Render<Approvals>();

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion, Requester);
        RequestEvents.PublishPreviewFinished(RequestId + 1);
        WaitForTheDispatcher(page);
        var ignored = Runner.CallsTo<ChangeRequestApprovals, ChangeRequestListDto>().Count;
        RequestEvents.PublishRequestChanged(RequestId + 1, 1, OtherRequester);
        WaitForTheDispatcher(page);

        Assert.AreEqual(1, ignored);
        Assert.HasCount(2, Runner.CallsTo<ChangeRequestApprovals, ChangeRequestListDto>(), "A request not listed yet, sent the same way, is read: the events above were heard.");
    }

    // Any request may have become one the approver decides, so the inbox can't tell events apart: it must not read once per event.
    [TestMethod]
    public void RapidEventsReadTheInboxOneAtATimeWithOneMoreReadQueued()
    {
        var counts = new Lock();
        var reads = 0;
        var inFlight = 0;
        var mostAtOnce = 0;
        Task held = Task.CompletedTask;
        Runner.AnswerWith<ChangeRequestApprovals, ChangeRequestListDto>(async () =>
        {
            Task wait;
            lock (counts)
            {
                reads++;
                mostAtOnce = Math.Max(mostAtOnce, ++inFlight);
                wait = held;
            }

            await wait;
            lock (counts)
            {
                inFlight--;
            }

            return new ChangeRequestListDto(Approver, [], MoreThanListed: false);
        });
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();
        var page = context.Render<Approvals>();
        int Reads()
        {
            lock (counts)
            {
                return reads;
            }
        }

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (counts)
        {
            held = release.Task;
        }

        for (var i = 1; i <= 5; i++)
        {
            RequestEvents.PublishRequestChanged(RequestId + i, 1, OtherRequester);
        }

        page.WaitForAssertion(() => Assert.AreEqual(2, Reads(), "The first load, then one read for the first event while the other four wait."));
        release.SetResult();
        page.WaitForState(() => Reads() == 3);
        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.ApprovalsEmpty}]")));

        Assert.AreEqual(3, Reads(), "The four events heard during a read make one more read, not four.");
        lock (counts)
        {
            Assert.AreEqual(1, mostAtOnce);
        }
    }

    // Before its first load answers, My requests can't tell which requests it lists: a change heard meanwhile is read after it.
    [TestMethod]
    public void AChangeHeardWhileMyRequestsFirstLoadsIsReadOnceThatLoadEnds()
    {
        var held = new HeldListReads();
        Runner.AnswerWith<ChangeRequestDrafts, ChangeRequestListDto>(held.ReadAsync);
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();
        var page = context.Render<MyRequests>();

        RequestEvents.PublishRequestChanged(RequestId + 1, 1, OtherRequester);
        held.Answer(0, Listing(listed: false));
        page.WaitForState(() => held.Count == 2);
        held.Answer(1, Listing());

        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestListItem}]")));
        Assert.AreEqual(2, held.Count);
        Assert.AreEqual(1, held.MostAtOnce, "The read the change asked for waits for the first load.");
    }

    [TestMethod]
    public void AChangeHeardWhileTheInboxFirstLoadsIsReadOnceThatLoadEnds()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        var held = new HeldListReads();
        Runner.AnswerWith<ChangeRequestApprovals, ChangeRequestListDto>(held.ReadAsync);
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();
        var page = context.Render<Approvals>();

        RequestEvents.PublishRequestChanged(RequestId + 1, 1, OtherRequester);
        held.Answer(0, Listing(listed: false));
        page.WaitForState(() => held.Count == 2);
        held.Answer(1, Listing());

        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestListItem}]")));
        Assert.AreEqual(2, held.Count);
        Assert.AreEqual(1, held.MostAtOnce, "The read the change asked for waits for the first load.");
    }

    [TestMethod]
    public void MyRequestsWhoseFirstLoadFailedShowsTheListOnTheNextChangeItHears()
    {
        Runner.Fail<ChangeRequestDrafts, ChangeRequestListDto>(new TimeoutException("Server=sql-test"));
        using var context = CreateContext();
        var page = context.Render<MyRequests>();
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.MyRequestsError}]"), "Arranged: the first load failed.");
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(Listing());
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion + 1, Requester);

        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestListItem}]")));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.MyRequestsError}]"));
    }

    // The command's own read of the list and a read an event asked for go through one queue.
    [TestMethod]
    public void TheInboxReadsAfterADecisionBesideItQueueBehindAReadAnEventStarted()
    {
        var held = new HeldListReads();
        using var context = CreateContext();
        var page = RenderInboxWithItsRequestOpen(context, held);
        RequestEvents.PublishRequestChanged(RequestId + 1, 1, OtherRequester);
        page.WaitForAssertion(() => Assert.AreEqual(2, held.Count, "Arranged: the event's read is held."));

        page.Find($"[data-testid={TestIds.RequestApprove}]").Click();
        FooterButton(page, "Approve v1").Click();
        page.WaitForAssertion(() => Assert.ContainsSingle(Runner.CommandsRunOn<ChangeRequestApprovals>()));
        var whileHeld = held.Count;
        held.Answer(1, Listing());
        page.WaitForState(() => held.Count == 3);
        held.Answer(2, Listing(listed: false));

        Assert.AreEqual(2, whileHeld, "The decision's read waits for the event's.");
        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.ApprovalsEmpty}]")));
        Assert.AreEqual(3, held.Count);
        Assert.AreEqual(1, held.MostAtOnce);
    }

    // The approver may act again at once: reading the list after the decision is not part of the decision. While a command
    // runs, its dialog stays open and the page's buttons do nothing.
    [TestMethod]
    public void TheRequestBesideTheInboxIsReadyAgainWhileTheListIsStillBeingRead()
    {
        var held = new HeldListReads();
        using var context = CreateContext();
        var page = RenderInboxWithItsRequestOpen(context, held);
        page.Find($"[data-testid={TestIds.RequestApprove}]").Click();
        FooterButton(page, "Approve v1").Click();
        page.WaitForState(() => held.Count == 2);

        page.WaitForAssertion(() => Assert.IsEmpty(page.FindAll(Dialogs)), TimeSpan.FromSeconds(2));
        page.Find($"[data-testid={TestIds.RequestReject}]").Click();

        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll(Dialogs)));
        Assert.AreEqual(2, held.Count, "Arranged: the list read the decision asked for is still held.");
        held.Answer(1, Listing());
        WaitForTheDispatcher(page);
    }

    // Under a steady stream of events each read is shown as it lands, not only when the stream stops.
    [TestMethod]
    public void EachInboxReadIsShownBeforeTheNextOneEnds()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        var held = new HeldListReads();
        Runner.AnswerWith<ChangeRequestApprovals, ChangeRequestListDto>(held.ReadAsync);
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();
        var page = context.Render<Approvals>();
        held.Answer(0, Listing(listed: false));
        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.ApprovalsEmpty}]")));

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion, Requester);
        RequestEvents.PublishRequestChanged(RequestId + 1, 1, OtherRequester);
        page.WaitForState(() => held.Count == 2);
        held.Answer(1, Listing());
        page.WaitForState(() => held.Count == 3);

        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestListItem}]")));
        held.Answer(2, Listing());
        WaitForTheDispatcher(page);
        Assert.AreEqual(1, held.MostAtOnce);
    }

    [TestMethod]
    public void WithoutAProjectTheNewRequestFormSaysWhoToAsk()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(new RequestFormDto([], [], MoreThanListed: false));
        using var context = CreateContext();

        var page = context.Render<NewRequest>();

        Assert.Contains("Ask an Admin to add you to a project.", page.Find($"[data-testid={TestIds.NewRequestNoProjects}]").TextContent);
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.NewRequestForm}]"));
    }

    [TestMethod]
    public void TheProposalFillsInAsTheFormIsAnswered()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        using var context = CreateContext();
        var page = context.Render<NewRequest>();
        Assert.Contains("The proposal builds here as you answer.", page.Find($"[data-testid={TestIds.NewRequestProposal}]").TextContent);

        page.Find($"[data-testid={TestIds.NewRequestProject}]").Change("1");
        page.WaitForElement($"[data-testid={TestIds.NewRequestEnvironment}] option[value='2']");
        page.Find($"[data-testid={TestIds.NewRequestEnvironment}]").Change("2");
        WaitForTheDispatcher(page);

        var proposal = page.Find($"[data-testid={TestIds.NewRequestProposal}]").TextContent;
        Assert.Contains("rg-billing-dev", proposal);
        Assert.Contains("Created from the form: no AI check.", proposal);
        Assert.IsFalse(page.Find($"[data-testid={TestIds.NewRequestCreate}]").HasAttribute("disabled"));
    }

    [TestMethod]
    public void TheProposalShowsTheValuesTypedAndPickedInTheBlueprintsFields()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        using var context = CreateContext();
        var page = context.Render<NewRequest>();
        page.Find($"[data-testid={TestIds.NewRequestProject}]").Change("1");
        page.WaitForElement($"[data-testid={TestIds.NewRequestEnvironment}] option[value='2']");
        page.Find($"[data-testid={TestIds.NewRequestEnvironment}]").Change("2");
        WaitForTheDispatcher(page);
        Assert.AreEqual("—", ProposalValue(page, "Account name"), "Arranged: nothing typed yet.");

        page.WaitForElement("[data-field='accountName']").Change("stbilling01");
        WaitForTheDispatcher(page);
        page.Find("select[data-field='sku']").Change("Standard_ZRS");
        WaitForTheDispatcher(page);

        Assert.AreEqual("stbilling01", ProposalValue(page, "Account name"));
        Assert.AreEqual("Standard_ZRS", ProposalValue(page, "SKU"));
        Assert.Contains("stbilling01", page.Find($"[data-testid={TestIds.NewRequestProposal}] .proposal-title").TextContent);
    }

    [TestMethod]
    public void EveryErrorCodeOfTheRequestServicesHasAnEnglishMessage()
    {
        var codes = new[]
            {
                typeof(ChangeRequestErrorCodes), typeof(PreviewErrorCodes), typeof(PreviewFailureCodes), typeof(DeploymentErrorCodes), typeof(BlueprintErrorCodes),
                typeof(TemplateGateCodes), typeof(RequestScope), typeof(PlatformRunCodes),
            }
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(field => field.IsLiteral && field.FieldType == typeof(string)))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Concat([ProjectErrorCodes.EnvironmentHasChangeRequests, ProjectErrorCodes.EnvironmentHasOpenChangeRequests])
            .ToList();

        var missing = codes.Where(code => DomainErrorTranslator.Describe(code) is null).ToList();

        Assert.IsGreaterThan(50, codes.Count, "The code classes moved: the reflection found too few codes.");
        Assert.IsEmpty(missing, string.Join(", ", missing));
    }

    [TestMethod]
    [DataRow(PreviewErrorCodes.RoleNotAllowed, true, ChangeRequestStatus.Draft)]
    [DataRow(PreviewErrorCodes.NotAuthor, false, ChangeRequestStatus.Submitted)]
    [DataRow(PreviewErrorCodes.NotAllowedInStatus, true, ChangeRequestStatus.Cancelled)]
    public void AReaderWhoCanNotPreviewTheVersionIsToldWhyInsteadOfABareNoPreviewYet(string refusal, bool isMine, ChangeRequestStatus status)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: isMine, status: status, previewed: false, previewRefusalCode: refusal));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual($"No preview of v1 yet. {DomainErrorTranslator.Describe(refusal)}", page.Find($"[data-testid={TestIds.RequestNoPreview}]").TextContent.Trim());
    }

    [TestMethod]
    public void TheRoleRefusalSaysTheRoleCanNotPreview() =>
        Assert.StartsWith("Your role can't preview requests.", DomainErrorTranslator.Describe(PreviewErrorCodes.RoleNotAllowed)!);

    [TestMethod]
    public void ARequesterWhoMayPreviewTheirUnpreviewedDraftIsToldToEditTheParametersToPreviewANewVersion()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft, previewed: false));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual(
            "No preview of v1 yet. Edit the parameters to save and preview a new version.",
            page.Find($"[data-testid={TestIds.RequestNoPreview}]").TextContent.Trim());
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestEditParameters}]"));
    }

    [TestMethod]
    public void AnUnpreviewedDraftWhoseBlueprintIsGoneIsNotToldToEditParametersThePageDoesNotOffer()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft, previewed: false) with { Blueprint = null });
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("No preview of v1 yet.", page.Find($"[data-testid={TestIds.RequestNoPreview}]").TextContent.Trim());
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestEditParameters}]"));
    }

    [TestMethod]
    public void TheReasonLimitIsWordedAsTheLimitTheServiceApplies() =>
        Assert.Contains($"at most {ChangeRequestApprovals.ReasonMaxLength} characters", DomainErrorTranslator.Describe(ChangeRequestErrorCodes.ReasonTooLong)!);

    [TestMethod]
    public void DownloadIsOfferedOnlyOnceTheRequestIsApprovedAndTheFilesStayReadableOnThePage()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestDownload}]"));
        Assert.HasCount(2, page.Find($"[data-testid={TestIds.RequestScripts}]").QuerySelectorAll("details.file"));
    }

    [TestMethod]
    public void APendingPreviewIsNotReadAgainOnATimer()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(previewStatus: PreviewRunStatus.Running));
        using var context = CreateContext();
        var page = RenderDetail(context);
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestPreviewPending}]"), "Arranged: the preview is pending.");
        var readsAfterTheLoad = Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>().Count;

        ((FakeTimeProvider)context.Services.GetRequiredService<TimeProvider>()).Advance(TimeSpan.FromMinutes(1));
        WaitForTheDispatcher(page);

        Assert.HasCount(readsAfterTheLoad, Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>());
    }

    [TestMethod]
    public void ADialogConfirmsTheRequestItWasOpenedForEvenWhenThePageMovesToAnotherMeanwhile()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        Runner.Complete<ChangeRequestApprovals>();
        using var context = CreateContext();
        var page = RenderDetail(context);
        page.Find($"[data-testid={TestIds.RequestApprove}]").Click();

        page.FindComponent<RequestDetail>().Render(parameters => parameters.Add(detail => detail.ChangeRequestId, RequestId + 1));
        FooterButton(page, "Approve v1").Click();
        WaitForTheDispatcher(page);

        var captured = Assert.ContainsSingle(Runner.CommandsRunOn<ChangeRequestApprovals>()).Captured.OfType<int>().ToList();
        Assert.Contains(RequestId, captured);
        Assert.DoesNotContain(RequestId + 1, captured);
    }

    [TestMethod]
    public void AfterARefusedPreviewTheSavedVersionsValuesStayLockedAndTheRetryPreviewsThem()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        var created = new Queue<int>([41, 1]);
        Runner.AnswerWith<ChangeRequestDrafts, int>(() => Task.FromResult(created.Dequeue()));
        Runner.Answer<ChangeRequestDrafts, ChangeRequestDetailDto>(Page(isMine: true, status: ChangeRequestStatus.Draft).Request);
        var queues = 0;
        Runner.AnswerWith<RequestPreviews, int>(() => ++queues == 1
            ? Task.FromException<int>(new DomainException(PreviewErrorCodes.TooManyOpen, DomainErrorKind.Rule, "Too many open previews."))
            : Task.FromResult(1));
        using var context = CreateContext();
        var page = context.Render<NewRequest>();
        page.Find($"[data-testid={TestIds.NewRequestProject}]").Change("1");
        page.WaitForElement($"[data-testid={TestIds.NewRequestEnvironment}] option[value='2']");
        page.Find($"[data-testid={TestIds.NewRequestEnvironment}]").Change("2");
        page.WaitForElement("[data-field='accountName']").Change("stbilling01");
        WaitForTheDispatcher(page);
        page.Find($"[data-testid={TestIds.NewRequestCreate}]").Click();
        WaitForTheDispatcher(page);
        Assert.AreEqual(DomainErrorTranslator.Describe(PreviewErrorCodes.TooManyOpen), page.Find($"[data-testid={TestIds.NewRequestError}]").TextContent.Trim());

        Assert.IsEmpty(page.FindAll("select[data-field='sku']"), "Version 1 is saved with these values: they can't change under its preview.");
        page.Find($"[data-testid={TestIds.NewRequestCreate}]").Click();
        WaitForTheDispatcher(page);

        var queued = Runner.CallsTo<RequestPreviews, int>();
        Assert.HasCount(2, queued);
        Assert.IsTrue(queued.All(call => call.Captured.OfType<DeploymentInputs>().Single().Values["sku"] == "Standard_LRS"));
        Assert.EndsWith("/requests/41", context.Services.GetRequiredService<NavigationManager>().Uri);
    }

    [TestMethod]
    [DataRow("a\u202Eb\u200Bc", "a[U+202E]b[U+200B]c")]
    [DataRow("tag\U000E0041\U000E007Fend", "tag[U+E0041][U+E007F]end")]
    [DataRow("beam\U0001D173\U0001D17Ax", "beam[U+1D173][U+1D17A]x")]
    [DataRow("storage \U0001F600 stays", "storage \U0001F600 stays")]
    public void HiddenCharactersOfAzureTextAreWrittenOutAsCodePoints(string text, string shown) =>
        Assert.AreEqual(shown, RequestText.Visible(text));

    [TestMethod]
    public void MyRequestsNamesItsItemsWithoutLoadingTheWholeForm()
    {
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(new ChangeRequestListDto(Requester, [Page().Request.Summary], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();

        context.Render<MyRequests>();

        Assert.IsFalse(Runner.WasCalled<ChangeRequestViews, RequestFormDto>());
    }

    private void Decides(bool decides) => Runner.Answer<ChangeRequestApprovals, bool>(decides);

    private static ChangeRequestListDto Listing(bool listed = true) => new(Requester, listed ? [Page().Request.Summary] : [], MoreThanListed: false);

    // The inbox with the request open beside it, its first list read answered and every later one held.
    private IRenderedComponent<ContainerFragment> RenderInboxWithItsRequestOpen(BunitContext context, HeldListReads held)
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        Runner.Complete<ChangeRequestApprovals>();
        Runner.AnswerWith<ChangeRequestApprovals, ChangeRequestListDto>(held.ReadAsync);
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        context.JSInterop.Setup<bool>("Microsoft.FluentUI.Blazor.Components.Dialog.ShouldHandleShortcut", _ => true).SetResult(true);
        var page = context.Render(builder =>
        {
            builder.OpenComponent<FluentDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<Approvals>(1);
            builder.CloseComponent();
        });
        held.Answer(0, Listing());
        page.WaitForAssertion(() => Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestApprove}]")));
        return page;
    }

    private static IRenderedComponent<ContainerFragment> RenderDetail(BunitContext context)
    {
        // In a browser Fluent's script answers whether the key press belongs to the dialog; Loose mode would answer false.
        context.JSInterop.Setup<bool>("Microsoft.FluentUI.Blazor.Components.Dialog.ShouldHandleShortcut", _ => true).SetResult(true);
        return context.Render(builder =>
        {
            builder.OpenComponent<FluentDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<RequestDetail>(1);
            builder.AddAttribute(2, nameof(RequestDetail.ChangeRequestId), RequestId);
            builder.CloseComponent();
        });
    }

    // Fluent renders the footer outside the dialog's own content, so its buttons are looked for in the dialog element around it.
    // The click that opens the dialog may still be waiting for the dispatcher.
    private static IElement FooterButton(IRenderedComponent<ContainerFragment> page, string text) =>
        page.WaitForElement(Dialogs).Closest("fluent-dialog")!.QuerySelectorAll("fluent-button").Single(button => button.TextContent.Trim() == text);

    private static string ProposalValue(IRenderedComponent<NewRequest> page, string label) =>
        page.FindAll($"[data-testid={TestIds.NewRequestProposal}] .parameter")
            .Single(parameter => parameter.QuerySelector("dt")!.TextContent == label)
            .QuerySelector("dd")!.TextContent.Trim();

    private static BlueprintDto Blueprint() => new(
        BlueprintRegistry.StoragePrivate.Key,
        BlueprintRegistry.StoragePrivate.Version,
        "Storage account (private)",
        [EnvironmentKind.Dev, EnvironmentKind.Test, EnvironmentKind.Prod],
        [
            new BlueprintFieldDto("accountName", IsInstance: true, Choices: null, MinLength: 3, MaxLength: 24, BlueprintRegistry.LowerCaseLettersAndDigits),
            new BlueprintFieldDto("sku", IsInstance: false, ["Standard_LRS", "Standard_ZRS"], 0, 0, null),
        ]);

    private static RequestListNamesDto Names(bool production = false) => new([new NamedEnvironmentDto(2, 1, "Billing", "dev", production)], [Blueprint()]);

    private static RequestFormDto Form(bool production = false) => new(
        [new FormProjectDto(1, "billing", "Billing", [new FormEnvironmentDto(2, 1, "dev", EnvironmentKind.Dev, production, Subscription, "rg-billing-dev")])],
        [Blueprint()],
        MoreThanListed: false);

    private static ChangeRequestPageDto Page(
        bool isMine = false,
        ChangeRequestStatus status = ChangeRequestStatus.Submitted,
        bool production = false,
        bool awaitingSecond = false,
        IReadOnlyList<PreviewChangeDto>? changes = null,
        bool superseded = false,
        bool approvedLatest = false,
        bool showsDeployment = true,
        PreviewRunStatus previewStatus = PreviewRunStatus.Succeeded,
        bool previewed = true,
        string? previewRefusalCode = null,
        bool mayMarkRun = false,
        RequestRunHistoryDto? runHistory = null,
        ChangeRequestOrigin origin = ChangeRequestOrigin.Form)
    {
        var versionCount = superseded ? 2 : 1;
        var summary = new ChangeRequestSummaryDto(
            RequestId, RequestVersion, ProjectId: 1, EnvironmentId: 2, "stack-billing.e2.storage-private.stbilling01", status, RequesterUserId: Requester, versionCount, Now,
            origin, awaitingSecond);
        IReadOnlyList<ChangeRequestVersionDto> versions = superseded
            ? [new(1, new string('a', 64), 7, Now, SupersededAtUtc: Now, []), new(2, LatestHash, 7, Now, null, [])]
            : [new(1, LatestHash, 7, Now, null, [])];
        var preview = previewStatus == PreviewRunStatus.Succeeded
            ? new PreviewRunDto(
                1, RequestId, versionCount, LatestHash, PreviewRunStatus.Succeeded, Now, Now.AddMinutes(15), Now, Now,
                new PreviewCountsDto(Create: 1, Delete: 0, Deploy: 0, Ignore: 0, Modify: 0, NoChange: 0, Unsupported: 0, Unknown: 0), HasDelete: false, ChangesOmitted: 0,
                changes ?? [new PreviewChangeDto(PreviewChangeKind.Create, "/subscriptions/x/resourceGroups/rg-billing-dev/providers/Microsoft.Storage/storageAccounts/stbilling01")],
                FailureCode: null, AzureErrorCode: null)
            : new PreviewRunDto(1, RequestId, versionCount, LatestHash, previewStatus, Now, Now.AddMinutes(15), Now, null, null, null, 0, [], null, null);
        var script = new RequestScriptDto(versionCount, LatestHash, [new DeploymentFile(DeploymentScriptGenerator.BashFileName, "echo preview"), new DeploymentFile("template.json", "{}")]);
        return new ChangeRequestPageDto(
            new ChangeRequestDetailDto(summary, versions, []),
            new RequestTargetDto(1, "billing", "Billing", 2, "dev", EnvironmentKind.Dev, production, Subscription, "rg-billing-dev"),
            isMine,
            approvedLatest,
            showsDeployment,
            Blueprint(),
            "stbilling01",
            showsDeployment && previewed ? preview : null,
            showsDeployment && previewed
                ? new RequestDeploymentDto(BlueprintRegistry.StoragePrivate.Key, 1, new Dictionary<string, string?> { ["accountName"] = "stbilling01", ["sku"] = "Standard_LRS" }, script, null)
                : null,
            [new RequestHistoryEntryDto(AuditEntry.ChangeRequestCreated, isMine ? RequestActor.You : RequestActor.Requester, Now, null, null)],
            MoreHistoryThanListed: false,
            previewRefusalCode,
            mayMarkRun,
            RunHistory: runHistory);
    }

    // Each list read waits until the test answers it by its number, so a test sees which reads overlap.
    private sealed class HeldListReads
    {
        private readonly Lock gate = new();
        private readonly List<TaskCompletionSource<ChangeRequestListDto>> reads = [];
        private int inFlight;
        private int mostAtOnce;

        public int Count
        {
            get
            {
                lock (gate)
                {
                    return reads.Count;
                }
            }
        }

        public int MostAtOnce
        {
            get
            {
                lock (gate)
                {
                    return mostAtOnce;
                }
            }
        }

        public async Task<ChangeRequestListDto> ReadAsync()
        {
            var read = new TaskCompletionSource<ChangeRequestListDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (gate)
            {
                reads.Add(read);
                mostAtOnce = Math.Max(mostAtOnce, ++inFlight);
            }

            try
            {
                return await read.Task;
            }
            finally
            {
                lock (gate)
                {
                    inFlight--;
                }
            }
        }

        public void Answer(int number, ChangeRequestListDto listing)
        {
            TaskCompletionSource<ChangeRequestListDto> read;
            lock (gate)
            {
                read = reads[number];
            }

            read.SetResult(listing);
        }
    }
}
