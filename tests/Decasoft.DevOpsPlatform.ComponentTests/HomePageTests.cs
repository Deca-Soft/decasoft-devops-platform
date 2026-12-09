using AngleSharp.Dom;
using Bunit;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;

namespace Decasoft.DevOpsPlatform.ComponentTests;

[TestClass]
public sealed class HomePageTests : ComponentTest
{
    private const int Reader = 7;
    private const int OtherPerson = 8;
    private const string DecideItems = $"[data-testid={TestIds.HomeDecideList}] [data-testid={TestIds.RequestListItem}]";
    private const string MineItems = $"[data-testid={TestIds.HomeMineList}] [data-testid={TestIds.RequestListItem}]";
    private const string RunItems = $"[data-testid={TestIds.HomeRunList}] [data-testid={TestIds.RequestListItem}]";
    private const string ActivityItems = $"[data-testid={TestIds.HomeActivityItem}]";

    [TestMethod]
    public void TheGreetingNamesThePersonByFirstNameAndThePlaceholderIsGone()
    {
        AnswerReads();
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        Assert.AreEqual("Hello, Ana", home.Find($"[data-testid={TestIds.HomeTitle}]").TextContent.Trim());
        Assert.DoesNotContain("Skeleton", home.Markup);
    }

    [TestMethod]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Admin)]
    public void ADecidingRoleSeesTheRequestsAwaitingItsDecisionEachLinkingToItsRequest(string role)
    {
        AnswerReads(deciding: Listed(Request(5, ChangeRequestStatus.Submitted)));
        using var context = CreateContext();

        var home = RenderHome(context, role);

        var item = Assert.ContainsSingle(home.FindAll(DecideItems));
        Assert.AreEqual("/requests/5", item.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Storage account (private) stacct5", item.TextContent);
        Assert.Contains("Awaiting approval", item.TextContent);
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]"));
    }

    // Rejected is final and nothing in it is actionable; Recent activity already shows the rejection.
    [TestMethod]
    public void ARequesterSeesOnlyTheirDraftsAndNeverReadsTheApproversInbox()
    {
        AnswerReads(mine: Listed(
            Request(11, ChangeRequestStatus.Draft),
            Request(12, ChangeRequestStatus.Submitted),
            Request(13, ChangeRequestStatus.Rejected),
            Request(14, ChangeRequestStatus.Approved),
            Request(15, ChangeRequestStatus.Cancelled),
            Request(16, ChangeRequestStatus.Verified)));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        var item = Assert.ContainsSingle(home.FindAll(MineItems));
        Assert.AreEqual("/requests/11", item.QuerySelector("a")!.GetAttribute("href"));
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeDecideList}]"));
        Assert.IsFalse(Runner.WasCalled<ChangeRequestApprovals, ChangeRequestListDto>(), "A Requester's roles decide nothing: the inbox would refuse them.");
    }

    [TestMethod]
    public void ARejectedRequestAloneLeavesNothingWaiting()
    {
        AnswerReads(mine: Listed(Request(13, ChangeRequestStatus.Rejected)));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        Assert.HasCount(1, home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]"));
        Assert.IsEmpty(home.FindAll(MineItems));
    }

    [TestMethod]
    public void ADraftWhoseLatestPreviewFailedSaysSoAndEveryOtherDraftSaysNotSubmitted()
    {
        AnswerReads(
            mine: Listed(Request(11, ChangeRequestStatus.Draft), Request(12, ChangeRequestStatus.Draft), Request(13, ChangeRequestStatus.Draft), Request(14, ChangeRequestStatus.Draft)),
            previews: [Preview(11, PreviewRunStatus.Failed), Preview(12, PreviewRunStatus.Succeeded), Preview(13, PreviewRunStatus.Running)]);
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        Assert.AreEqual(
            "Preview failed|Not submitted|Not submitted|Not submitted",
            string.Join('|', home.FindAll($"{MineItems} .item-badges").Select(badges => badges.TextContent.Trim())));
        Assert.DoesNotContain("Draft", home.Find($"[data-testid={TestIds.HomeMineList}]").TextContent);
    }

    // Sebs's comment 10122 on DOP-139: a preview cut off or never started is not a failure, here or in Recent activity.
    [TestMethod]
    public void ADraftWhoseLatestPreviewDidNotFinishSaysSoAsAWarningNotAFailure()
    {
        AnswerReads(
            mine: Listed(Request(11, ChangeRequestStatus.Draft), Request(12, ChangeRequestStatus.Draft)),
            activity: new NotificationListDto(Reader,
                [new NotificationItemDto(5, NotificationType.PreviewNotFinished, 11, "Storage account stacct11", Now.AddMinutes(-5), NotificationState.Unread, null)],
                MoreThanListed: false),
            previews: [Preview(11, PreviewRunStatus.NotFinished), Preview(12, PreviewRunStatus.Failed)]);
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        var badges = home.FindAll($"{MineItems} .item-badges fluent-badge");
        Assert.AreEqual("Preview didn't finish|Preview failed", string.Join('|', badges.Select(badge => badge.TextContent.Trim())));
        Assert.AreEqual("warning attn|danger ", $"{badges[0].GetAttribute("color")} {badges[0].ClassName}|{badges[1].GetAttribute("color")} {badges[1].ClassName}");
        Assert.AreEqual("Preview didn't finish", Assert.ContainsSingle(home.FindAll($"{ActivityItems} .item-type")).TextContent.Trim());
    }

    // One capped read for the drafts on screen: never one per draft, nor one for every request read.
    [TestMethod]
    public void OnlyTheShownDraftsPreviewsAreReadAndInOneCall()
    {
        AnswerReads(mine: Listed([.. Enumerable.Range(21, 6).Select(id => Request(id, ChangeRequestStatus.Draft)), Request(30, ChangeRequestStatus.Submitted)]));
        using var context = CreateContext();

        RenderHome(context, AppRoles.Requester);

        var call = Assert.ContainsSingle(Runner.CallsTo<RequestPreviews, IReadOnlyList<RequestPreviewStatusDto>>());
        Assert.AreEqual("21,22,23,24,25", string.Join(',', call.Captured.OfType<IReadOnlyCollection<int>>().Single()));
    }

    [TestMethod]
    public void WithNoDraftsNoPreviewIsRead()
    {
        AnswerReads(deciding: Listed(Request(5, ChangeRequestStatus.Submitted)), mine: Listed(Request(12, ChangeRequestStatus.Submitted)));
        using var context = CreateContext();

        RenderHome(context, AppRoles.Approver);

        Assert.IsFalse(Runner.WasCalled<RequestPreviews, IReadOnlyList<RequestPreviewStatusDto>>());
    }

    // A draft shown as "Not submitted" when its preview had failed would tell the person nothing is wrong.
    [TestMethod]
    public void APreviewReadThatFailsShowsTheSectionsErrorRatherThanUnlabelledDrafts()
    {
        AnswerReads(mine: Listed(Request(11, ChangeRequestStatus.Draft)));
        Runner.Fail<RequestPreviews, IReadOnlyList<RequestPreviewStatusDto>>(new TimeoutException("Server=sql-test"));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        Assert.AreEqual("What waits for you couldn't be loaded. Try again in a moment.", home.Find($"[data-testid={TestIds.HomeWaitingError}]").TextContent.Trim());
        Assert.IsEmpty(home.FindAll(MineItems));
        Assert.DoesNotContain("Server=", home.Markup);
    }

    [TestMethod]
    public void AnApproverAlsoSeesTheirOwnRequestsThatNeedThem()
    {
        AnswerReads(deciding: Listed(Request(5, ChangeRequestStatus.Submitted)), mine: Listed(Request(11, ChangeRequestStatus.Draft)));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Approver);

        Assert.HasCount(1, home.FindAll(DecideItems));
        Assert.AreEqual("/requests/11", Assert.ContainsSingle(home.FindAll(MineItems)).QuerySelector("a")!.GetAttribute("href"));
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.Admin)]
    public void WhenNothingWaitsTheSectionSaysSo(string role)
    {
        AnswerReads(mine: Listed(Request(12, ChangeRequestStatus.Submitted)));
        using var context = CreateContext();

        var home = RenderHome(context, role);

        var empty = home.Find($"[data-testid={TestIds.HomeWaitingEmpty}]");
        Assert.AreEqual("Nothing waits for you right now.", empty.TextContent.Trim());
        Assert.AreEqual("status", empty.GetAttribute("role"));
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeDecideList}], [data-testid={TestIds.HomeMineList}]"));
    }

    [TestMethod]
    public void MoreWaitingThanShownListsTheFirstFiveOfEachAndLinksToTheFullLists()
    {
        AnswerReads(
            deciding: Listed([.. Enumerable.Range(1, 7).Select(id => Request(id, ChangeRequestStatus.Submitted))]),
            mine: Listed([.. Enumerable.Range(21, 6).Select(id => Request(id, ChangeRequestStatus.Draft))]));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Approver);

        Assert.HasCount(5, home.FindAll(DecideItems));
        Assert.HasCount(5, home.FindAll(MineItems));
        Assert.Contains("7 requests", home.Find($"[data-testid={TestIds.HomeWaiting}]").TextContent);
        Assert.AreEqual("/approvals", home.Find($"[data-testid={TestIds.HomeDecideMore}]").GetAttribute("href"));
        Assert.AreEqual("/requests", home.Find($"[data-testid={TestIds.HomeMineMore}]").GetAttribute("href"));
    }

    [TestMethod]
    public void FiveOrFewerWaitingOfferNoLinkToTheFullList()
    {
        AnswerReads(deciding: Listed([.. Enumerable.Range(1, 5).Select(id => Request(id, ChangeRequestStatus.Submitted))]));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Approver);

        Assert.HasCount(5, home.FindAll(DecideItems));
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeDecideMore}], [data-testid={TestIds.HomeMineMore}]"));
    }

    [TestMethod]
    public void AnInboxCutShortSaysThereAreMoreThanItCounted()
    {
        AnswerReads(deciding: new ChangeRequestListDto(Reader, [.. Enumerable.Range(1, 3).Select(id => Request(id, ChangeRequestStatus.Submitted))], MoreThanListed: true));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Approver);

        Assert.Contains("More than 3 requests", home.Find($"[data-testid={TestIds.HomeWaiting}]").TextContent);
        Assert.AreEqual("/approvals", home.Find($"[data-testid={TestIds.HomeDecideMore}]").GetAttribute("href"));
    }

    // Only the newest requests are read: older drafts are unchecked, so the section must not read as all clear.
    [TestMethod]
    public void ARequesterWithMoreRequestsThanReadIsToldOnlyTheNewestWereChecked()
    {
        AnswerReads(mine: new ChangeRequestListDto(Reader, [Request(12, ChangeRequestStatus.Submitted)], MoreThanListed: true));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        Assert.AreEqual($"Only your {ChangeRequest.ListMaxCount} newest requests were checked.", home.Find($"[data-testid={TestIds.HomeMineCapped}]").TextContent.Trim());
    }

    [TestMethod]
    public void WaitingThatFailsToLoadShowsTheErrorWithoutItsCauseAndNoEmptyState()
    {
        AnswerReads();
        Runner.Fail<ChangeRequestDrafts, ChangeRequestListDto>(new TimeoutException("Server=sql-test"));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        Assert.AreEqual("What waits for you couldn't be loaded. Try again in a moment.", home.Find($"[data-testid={TestIds.HomeWaitingError}]").TextContent.Trim());
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]"));
        Assert.DoesNotContain("Server=", home.Markup);
    }

    [TestMethod]
    public void WhileTheSectionsLoadTheySaySo()
    {
        Runner.AnswerWith<ChangeRequestDrafts, ChangeRequestListDto>(() => new TaskCompletionSource<ChangeRequestListDto>().Task);
        Runner.AnswerWith<NotificationInbox, NotificationListDto>(() => new TaskCompletionSource<NotificationListDto>().Task);
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        Assert.AreEqual("Loading what waits for you…", home.Find($"[data-testid={TestIds.HomeWaiting}] [role=status]").TextContent.Trim());
        Assert.AreEqual("Loading your notifications…", home.Find($"[data-testid={TestIds.HomeActivity}] [role=status]").TextContent.Trim());
    }

    [TestMethod]
    public void RecentActivityListsTheFiveNewestNotificationsEachLinkingToItsRequest()
    {
        AnswerReads(activity: new NotificationListDto(Reader,
        [
            new NotificationItemDto(16, NotificationType.Rejected, 40, "Storage account stlogs01", Now.AddMinutes(-5), NotificationState.Unread, "<b>Use ZRS</b>"),
            .. Enumerable.Range(1, 5).Select(n => new NotificationItemDto(16 - n, NotificationType.PreviewSucceeded, 40 + n, "Storage account stdata", Now.AddDays(-n), NotificationState.Read, null)),
        ], MoreThanListed: false));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        var items = home.FindAll(ActivityItems);
        Assert.AreEqual("/requests/40|/requests/41|/requests/42|/requests/43|/requests/44", string.Join('|', items.Select(i => i.GetAttribute("href"))));
        Assert.AreEqual("Rejected|Unread|CR-40 · Storage account stlogs01|<b>Use ZRS</b>|5 min ago", Parts(items[0]));
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeActivity}] b"), "A reason is the approver's text, shown as text.");
        Assert.HasCount(1, home.FindAll($"[data-testid={TestIds.HomeActivityMore}]"));
    }

    [TestMethod]
    public void AnApprovalItemThatNoLongerNeedsTheReaderSaysSo()
    {
        AnswerReads(activity: new NotificationListDto(Reader,
            [new NotificationItemDto(3, NotificationType.ApprovalNeeded, 41, "Storage account stdata02", Now.AddDays(-2), NotificationState.NoLongerNeedsYou, null)], MoreThanListed: false));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Approver);

        Assert.AreEqual("Approval needed|No longer needs you|CR-41 · Storage account stdata02|2 days ago", Parts(Assert.ContainsSingle(home.FindAll(ActivityItems))));
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeActivityMore}]"));
    }

    [TestMethod]
    public void WithNoNotificationsRecentActivitySaysSo()
    {
        AnswerReads();
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        var empty = home.Find($"[data-testid={TestIds.HomeActivityEmpty}]");
        Assert.AreEqual("You have no notifications yet.", empty.TextContent.Trim());
        Assert.AreEqual("status", empty.GetAttribute("role"));
        Assert.IsEmpty(home.FindAll(ActivityItems));
    }

    [TestMethod]
    public void RecentActivityThatFailsToLoadShowsTheErrorWithoutItsCause()
    {
        AnswerReads();
        Runner.Fail<NotificationInbox, NotificationListDto>(new TimeoutException("Server=sql-test"));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        Assert.AreEqual("Your notifications couldn't be loaded. Try again in a moment.", home.Find($"[data-testid={TestIds.HomeActivityError}]").TextContent.Trim());
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeActivityEmpty}]"));
        Assert.DoesNotContain("Server=", home.Markup);
    }

    [TestMethod]
    public void AViewerSeesNoRequestSectionsAndNothingIsRead()
    {
        AnswerReads(deciding: Listed(Request(5, ChangeRequestStatus.Submitted)), mine: Listed(Request(11, ChangeRequestStatus.Draft)));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Viewer);

        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeWaiting}], [data-testid={TestIds.HomeActivity}]"));
        Assert.IsFalse(Runner.WasCalled<ChangeRequestApprovals, ChangeRequestListDto>());
        Assert.IsFalse(Runner.WasCalled<ChangeRequestDrafts, ChangeRequestListDto>());
        Assert.IsFalse(Runner.WasCalled<NotificationInbox, NotificationListDto>());
        Assert.IsFalse(Runner.WasCalled<RequestPreviews, IReadOnlyList<RequestPreviewStatusDto>>());
        Assert.HasCount(1, home.FindAll($"[data-testid={TestIds.HomeHowItWorks}]"));
    }

    [TestMethod]
    [DataRow(AppRoles.Viewer, "Inventory → /inventory")]
    [DataRow(AppRoles.Requester, "New request → /requests/new|Inventory → /inventory")]
    [DataRow(AppRoles.Approver, "New request → /requests/new|Inventory → /inventory|Approvals → /approvals")]
    [DataRow(AppRoles.BackupApprover, "New request → /requests/new|Inventory → /inventory|Approvals → /approvals")]
    [DataRow(AppRoles.Admin, "New request → /requests/new|Inventory → /inventory|Approvals → /approvals|Projects → /projects")]
    public void QuickActionsFollowTheNavsRoleRules(string role, string expected)
    {
        AnswerReads();
        using var context = CreateContext();

        var home = RenderHome(context, role);

        var actions = home.FindAll($"[data-testid={TestIds.HomeQuickActions}] a");
        Assert.AreEqual(expected, string.Join('|', actions.Select(a => $"{a.TextContent.Trim()} → {a.GetAttribute("href")}")));
    }

    [TestMethod]
    public void HowItWorksWalksFromRequestThroughPreviewApprovalAndDownloadToMarkingItAsRun()
    {
        AnswerReads();
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        var steps = home.FindAll($"[data-testid={TestIds.HomeHowItWorks}] li strong").Select(s => s.TextContent.Trim());
        Assert.AreEqual("Request|Preview|Approval|Download|Mark as run", string.Join('|', steps));
    }

    [TestMethod]
    public void AnApproverSeesANewlySubmittedRequestWithoutAReload()
    {
        AnswerReads();
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Approver);
        Assert.HasCount(1, home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]"), "Arranged: nothing waits.");
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(Listed(Request(5, ChangeRequestStatus.Submitted, version: 3)));

        RequestEvents.PublishRequestChanged(5, 3, OtherPerson);

        home.WaitForAssertion(() => Assert.HasCount(1, home.FindAll(DecideItems)));
        Assert.HasCount(2, Runner.CallsTo<ChangeRequestApprovals, ChangeRequestListDto>());
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]"));
    }

    // A Requester's list is their own newest requests, so another person's change never brings one into it.
    [TestMethod]
    public void ARequesterReadsNothingForAnotherRequestsChangeOrPreviewOrAVersionItHas()
    {
        AnswerReads(mine: Listed(Request(11, ChangeRequestStatus.Draft, version: 2)));
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Requester);

        RequestEvents.PublishRequestChanged(99, 1, OtherPerson);
        RequestEvents.PublishPreviewFinished(99);
        RequestEvents.PublishRequestChanged(11, 2, Reader);
        WaitForTheDispatcher(home);
        var ignored = Runner.CallsTo<ChangeRequestDrafts, ChangeRequestListDto>().Count;
        RequestEvents.PublishRequestChanged(11, 3, Reader);
        WaitForTheDispatcher(home);

        Assert.AreEqual(1, ignored);
        Assert.HasCount(2, Runner.CallsTo<ChangeRequestDrafts, ChangeRequestListDto>(), "A change to a listed request, sent the same way, is read: the events above were heard.");
    }

    [TestMethod]
    public void AListedDraftsPreviewFailingShowsWithoutAReload()
    {
        AnswerReads(mine: Listed(Request(11, ChangeRequestStatus.Draft)));
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Requester);
        Assert.Contains("Not submitted", home.Find(MineItems).TextContent, "Arranged: no preview failed yet.");
        Runner.Answer<RequestPreviews, IReadOnlyList<RequestPreviewStatusDto>>([Preview(11, PreviewRunStatus.Failed)]);

        RequestEvents.PublishPreviewFinished(11);

        home.WaitForAssertion(() => Assert.Contains("Preview failed", home.Find(MineItems).TextContent));
    }

    [TestMethod]
    public void ANotificationForTheReaderShowsWithoutAReloadAndOneForOthersReadsNothing()
    {
        AnswerReads();
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Requester);
        Assert.HasCount(1, home.FindAll($"[data-testid={TestIds.HomeActivityEmpty}]"), "Arranged: no notifications.");

        RequestEvents.PublishNotificationsChanged([Reader + 1]);
        WaitForTheDispatcher(home);
        var readsAfterOthers = Runner.CallsTo<NotificationInbox, NotificationListDto>().Count;
        Runner.Answer<NotificationInbox, NotificationListDto>(new NotificationListDto(Reader,
            [new NotificationItemDto(1, NotificationType.Approved, 40, "Storage account stlogs01", Now, NotificationState.Unread, null)], MoreThanListed: false));
        RequestEvents.PublishNotificationsChanged([Reader + 1, Reader]);

        home.WaitForAssertion(() => Assert.HasCount(1, home.FindAll(ActivityItems)));
        Assert.AreEqual(1, readsAfterOthers, "Another person's notifications cost this page nothing.");
    }

    [TestMethod]
    public void OpeningAnUnreadRecentActivityItemMarksItReadAndOpeningAReadOneRunsNothing()
    {
        AnswerReads(activity: new NotificationListDto(Reader,
        [
            new NotificationItemDto(12, NotificationType.Approved, 40, "Storage account stlogs01", Now, NotificationState.Unread, null),
            new NotificationItemDto(11, NotificationType.PreviewSucceeded, 40, "Storage account stlogs01", Now, NotificationState.Read, null),
        ], MoreThanListed: false));
        Runner.Complete<NotificationInbox>();
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Requester);

        home.FindAll(ActivityItems)[0].Click();
        home.FindAll(ActivityItems)[1].Click();

        var marked = Assert.ContainsSingle(Runner.CommandsRunOn<NotificationInbox>());
        Assert.AreEqual(12, marked.Captured.OfType<NotificationItemDto>().Single().NotificationId);
    }

    [TestMethod]
    public void ARequestersOwnNewDraftShowsWithoutAReload()
    {
        AnswerReads();
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Requester);
        Assert.HasCount(1, home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]"), "Arranged: nothing waits.");
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(Listed(Request(21, ChangeRequestStatus.Draft)));

        RequestEvents.PublishRequestChanged(21, 1, Reader);

        home.WaitForAssertion(() => Assert.AreEqual("/requests/21", Assert.ContainsSingle(home.FindAll(MineItems)).QuerySelector("a")!.GetAttribute("href")));
        Assert.HasCount(2, Runner.CallsTo<ChangeRequestDrafts, ChangeRequestListDto>());
    }

    // As Recent activity: a first read that failed never learned whose requests are listed, so no change is matched to the page.
    [TestMethod]
    public void AFirstReadThatFailedReadsNothingMoreForAnyonesChange()
    {
        AnswerReads();
        Runner.Fail<ChangeRequestApprovals, ChangeRequestListDto>(new TimeoutException("Server=sql-test"));
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Approver);
        Assert.HasCount(1, home.FindAll($"[data-testid={TestIds.HomeWaitingError}]"), "Arranged: the first read failed.");

        RequestEvents.PublishRequestChanged(5, 1, OtherPerson);
        RequestEvents.PublishRequestChanged(6, 1, Reader);
        RequestEvents.PublishPreviewFinished(6);
        WaitForTheDispatcher(home);

        Assert.HasCount(1, Runner.CallsTo<ChangeRequestApprovals, ChangeRequestListDto>());
    }

    [TestMethod]
    public void ARefusedReadShowsTheAccessMessageAndHearsNothingMore()
    {
        AnswerReads();
        Runner.Fail<ChangeRequestDrafts, ChangeRequestListDto>(new DomainException(AuthErrorCodes.Forbidden, DomainErrorKind.Forbidden, "The user may not read requests."));
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Requester);

        RequestEvents.PublishRequestChanged(5, 1, Reader);
        RequestEvents.PublishPreviewFinished(5);
        WaitForTheDispatcher(home);

        Assert.AreEqual(DomainErrorTranslator.Forbidden.Text, home.Find($"[data-testid={TestIds.HomeWaiting}] [data-testid={TestIds.AccessMessage}]").TextContent.Trim());
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeWaitingError}], [data-testid={TestIds.HomeWaitingEmpty}]"));
        Assert.HasCount(1, Runner.CallsTo<ChangeRequestDrafts, ChangeRequestListDto>());
    }

    [TestMethod]
    public void AChangeHeardWhileTheFirstReadRunsIsReadOnceItEnds()
    {
        AnswerReads();
        var firstRead = new TaskCompletionSource<ChangeRequestListDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        Runner.AnswerWith<ChangeRequestApprovals, ChangeRequestListDto>(() => firstRead.Task);
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Approver);

        RequestEvents.PublishRequestChanged(5, 1, OtherPerson);
        WaitForTheDispatcher(home);
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(Listed(Request(5, ChangeRequestStatus.Submitted)));
        firstRead.SetResult(Listed());

        home.WaitForAssertion(() => Assert.HasCount(1, home.FindAll(DecideItems)));
        Assert.HasCount(2, Runner.CallsTo<ChangeRequestApprovals, ChangeRequestListDto>());
    }

    [TestMethod]
    [DataRow(Reader, 2)]
    [DataRow(OtherPerson, 1)]
    public void ANewRequestHeardWhileARequestersFirstReadRunsIsReadAfterItOnlyWhenItIsTheirs(int requesterUserId, int reads)
    {
        AnswerReads();
        var firstRead = new TaskCompletionSource<ChangeRequestListDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        Runner.AnswerWith<ChangeRequestDrafts, ChangeRequestListDto>(() => firstRead.Task);
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Requester);

        RequestEvents.PublishRequestChanged(21, 1, requesterUserId);
        WaitForTheDispatcher(home);
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(Listed());
        firstRead.SetResult(Listed());
        home.WaitForAssertion(() => Assert.HasCount(1, home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]")));
        WaitForTheDispatcher(home);

        Assert.HasCount(reads, Runner.CallsTo<ChangeRequestDrafts, ChangeRequestListDto>());
    }

    // Older requests than the newest read were never checked and may hold no draft at all: the drafts read are a floor, not a
    // count to exceed. The decisions list beside it was not cut, so its count stays exact.
    [TestMethod]
    public void DraftsFromACappedListAreCountedAsAtLeastTheDraftsRead()
    {
        AnswerReads(
            deciding: Listed(Request(5, ChangeRequestStatus.Submitted)),
            mine: new ChangeRequestListDto(Reader, [Request(11, ChangeRequestStatus.Draft), Request(12, ChangeRequestStatus.Draft)], MoreThanListed: true));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Approver);

        Assert.AreEqual("1 request|At least 2 requests", string.Join('|', home.FindAll($"[data-testid={TestIds.HomeWaiting}] .group-count").Select(count => count.TextContent.Trim())));
    }

    [TestMethod]
    public void OneDraftFromACappedListIsCountedAsAtLeastOneRequest()
    {
        AnswerReads(mine: new ChangeRequestListDto(Reader, [Request(11, ChangeRequestStatus.Draft)], MoreThanListed: true));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        Assert.AreEqual("At least 1 request", home.Find($"[data-testid={TestIds.HomeWaiting}] .group-count").TextContent.Trim());
    }

    // The count and "See all" must describe the list on screen: a re-read that failed part way changed neither.
    [TestMethod]
    public void AReReadThatFailsAfterTheInboxAnsweredKeepsTheLastReadsCountAndLink()
    {
        AnswerReads(deciding: Listed(Request(5, ChangeRequestStatus.Submitted)));
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Approver);
        Assert.AreEqual("1 request", home.Find($"[data-testid={TestIds.HomeWaiting}] .group-count").TextContent.Trim(), "Arranged: one request, not cut short.");
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(new ChangeRequestListDto(
            Reader, [Request(5, ChangeRequestStatus.Submitted, version: 2), Request(6, ChangeRequestStatus.Submitted)], MoreThanListed: true));
        Runner.Fail<ChangeRequestDrafts, ChangeRequestListDto>(new TimeoutException("Server=sql-test"));

        RequestEvents.PublishRequestChanged(5, 2, OtherPerson);

        home.WaitForAssertion(() => Assert.HasCount(1, home.FindAll($"[data-testid={TestIds.HomeWaitingError}]")));
        Assert.AreEqual("/requests/5", Assert.ContainsSingle(home.FindAll(DecideItems)).QuerySelector("a")!.GetAttribute("href"));
        Assert.AreEqual("1 request", home.Find($"[data-testid={TestIds.HomeWaiting}] .group-count").TextContent.Trim());
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeDecideMore}]"));
    }

    [TestMethod]
    public void ACappedListWithNoDraftsNeverSaysNothingWaits()
    {
        AnswerReads(mine: new ChangeRequestListDto(Reader, [Request(12, ChangeRequestStatus.Submitted)], MoreThanListed: true));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Requester);

        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]"));
        Assert.HasCount(1, home.FindAll($"[data-testid={TestIds.HomeMineCapped}]"));
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    public void AnApprovedRequestTheReaderMayMarkAsRunWaitsForThemLinkingToItsRequest(string role)
    {
        AnswerReads(mine: Listed(Request(14, ChangeRequestStatus.Approved)), ready: Listed(Request(14, ChangeRequestStatus.Approved)));
        using var context = CreateContext();

        var home = RenderHome(context, role);

        var item = Assert.ContainsSingle(home.FindAll(RunItems));
        Assert.AreEqual("/requests/14", item.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Approved", item.TextContent);
        Assert.IsEmpty(home.FindAll(MineItems), "Your requests to act on lists only drafts.");
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]"));
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    public void AFailedRequestTheReaderMayRetryWaitsForThemToChooseHowToRecover(string role)
    {
        AnswerReads(recover: new FailedRequestListDto([Request(15, ChangeRequestStatus.Failed)], MoreThanListed: false));
        using var context = CreateContext();

        var home = RenderHome(context, role);

        var item = Assert.ContainsSingle(home.FindAll($"[data-testid={TestIds.HomeRecoverList}] [data-testid={TestIds.RequestListItem}]"));
        Assert.AreEqual("/requests/15", item.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Choose how to recover", home.Find($"[data-testid={TestIds.HomeWaiting}]").TextContent);
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]"));
    }

    [TestMethod]
    [DataRow(AppRoles.Approver, "/approvals", "See all in Approvals")]
    [DataRow(AppRoles.Requester, "/requests", "See all in My requests")]
    public void MoreApprovedRequestsReadyToRunThanShownLinkToTheFullList(string role, string href, string text)
    {
        AnswerReads(ready: Listed([.. Enumerable.Range(31, 6).Select(id => Request(id, ChangeRequestStatus.Approved))]));
        using var context = CreateContext();

        var home = RenderHome(context, role);

        Assert.HasCount(5, home.FindAll(RunItems));
        var more = home.Find($"[data-testid={TestIds.HomeRunMore}]");
        Assert.AreEqual($"{href}|{text}", $"{more.GetAttribute("href")}|{more.TextContent.Trim()}");
    }

    [TestMethod]
    public void FiveOrFewerApprovedRequestsReadyToRunOfferNoLinkToTheFullList()
    {
        AnswerReads(ready: Listed([.. Enumerable.Range(31, 5).Select(id => Request(id, ChangeRequestStatus.Approved))]));
        using var context = CreateContext();

        var home = RenderHome(context, AppRoles.Approver);

        Assert.HasCount(5, home.FindAll(RunItems));
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeRunMore}]"));
    }

    [TestMethod]
    public void AnOpenHomeShowsARequestThatBecomesApprovedByPush()
    {
        AnswerReads(mine: Listed(Request(14, ChangeRequestStatus.Submitted, version: 2)));
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Requester);
        Assert.HasCount(1, home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]"), "Arranged: nothing waits.");
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(Listed(Request(14, ChangeRequestStatus.Approved, version: 3)));
        Runner.Answer<ChangeRequestRuns, ChangeRequestListDto>(Listed(Request(14, ChangeRequestStatus.Approved, version: 3)));

        RequestEvents.PublishRequestChanged(14, 3, Reader);

        home.WaitForAssertion(() => Assert.HasCount(1, home.FindAll(RunItems)));
        Assert.IsEmpty(home.FindAll($"[data-testid={TestIds.HomeWaitingEmpty}]"));
    }

    [TestMethod]
    public void AListedApprovedRequestMarkedAsRunByAnotherPersonLeavesTheListByPush()
    {
        AnswerReads(ready: Listed(Request(14, ChangeRequestStatus.Approved, version: 3)));
        using var context = CreateContext();
        var home = RenderHome(context, AppRoles.Approver);
        Assert.HasCount(1, home.FindAll(RunItems), "Arranged: one request to mark as run.");
        Runner.Answer<ChangeRequestRuns, ChangeRequestListDto>(Listed());

        RequestEvents.PublishRequestChanged(14, 3, OtherPerson);
        WaitForTheDispatcher(home);
        var ignored = Runner.CallsTo<ChangeRequestRuns, ChangeRequestListDto>().Count;
        RequestEvents.PublishRequestChanged(14, 4, OtherPerson);

        home.WaitForAssertion(() => Assert.IsEmpty(home.FindAll(RunItems)));
        Assert.AreEqual(1, ignored, "The version the list shows reads nothing.");
    }

    [TestMethod]
    public void AClosedHomeLetsGoOfTheNotifierAndHearsNothingMore()
    {
        AnswerReads();
        var before = RequestEvents.SubscriberCount;
        var context = CreateContext();
        RenderHome(context, AppRoles.Approver);
        var whileOpen = RequestEvents.SubscriberCount;

        context.Dispose();
        RequestEvents.PublishRequestChanged(5, 1, OtherPerson);
        RequestEvents.PublishNotificationsChanged([Reader]);

        Assert.AreEqual(before + 2, whileOpen, "The open page listens for request changes and for the reader's notifications.");
        Assert.AreEqual(before, RequestEvents.SubscriberCount);
        Assert.HasCount(1, Runner.CallsTo<ChangeRequestApprovals, ChangeRequestListDto>());
        Assert.HasCount(1, Runner.CallsTo<NotificationInbox, NotificationListDto>());
    }

    private static IRenderedComponent<Home> RenderHome(BunitContext context, params string[] roles)
    {
        var authorization = context.AddAuthorization();
        authorization.SetAuthorized("Ana Lopez");
        authorization.SetRoles(roles);
        return context.Render<Home>();
    }

    private void AnswerReads(
        ChangeRequestListDto? deciding = null,
        ChangeRequestListDto? mine = null,
        NotificationListDto? activity = null,
        IReadOnlyList<RequestPreviewStatusDto>? previews = null,
        ChangeRequestListDto? ready = null,
        FailedRequestListDto? recover = null)
    {
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(deciding ?? Listed());
        Runner.Answer<ChangeRequestDrafts, ChangeRequestListDto>(mine ?? Listed());
        Runner.Answer<ChangeRequestRuns, ChangeRequestListDto>(ready ?? Listed());
        Runner.Answer<ChangeRequestRuns, FailedRequestListDto>(recover ?? new FailedRequestListDto([], MoreThanListed: false));
        Runner.Answer<RequestPreviews, IReadOnlyList<RequestPreviewStatusDto>>(previews ?? []);
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(new RequestListNamesDto([new NamedEnvironmentDto(2, 1, "Billing", "dev", IsProduction: false)], [Blueprint()]));
        Runner.Answer<NotificationInbox, NotificationListDto>(activity ?? new NotificationListDto(Reader, [], MoreThanListed: false));
    }

    private static ChangeRequestListDto Listed(params ChangeRequestSummaryDto[] requests) => new(Reader, requests, MoreThanListed: false);

    private static RequestPreviewStatusDto Preview(int changeRequestId, PreviewRunStatus status) => new(changeRequestId, VersionNumber: 1, status);

    private static ChangeRequestSummaryDto Request(int id, ChangeRequestStatus status, int version = 1) => new(
        id, version, ProjectId: 1, EnvironmentId: 2, $"stack-billing.e2.storage-private.stacct{id}", status, RequesterUserId: Reader, VersionCount: 1, Now.AddMinutes(-id),
        ChangeRequestOrigin.Form, AwaitingSecondApproval: false);

    private static BlueprintDto Blueprint() => new(
        BlueprintRegistry.StoragePrivate.Key, BlueprintRegistry.StoragePrivate.Version, "Storage account (private)", [EnvironmentKind.Dev], []);

    private static string Parts(IElement item) =>
        string.Join('|', item.QuerySelectorAll(".item-type, .item-state, .item-title, .item-reason, .item-time").Select(part => part.TextContent.Trim()));
}
