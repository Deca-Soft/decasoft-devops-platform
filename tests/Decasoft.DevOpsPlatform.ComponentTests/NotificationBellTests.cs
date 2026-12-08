using Bunit;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Notifications;

namespace Decasoft.DevOpsPlatform.ComponentTests;

[TestClass]
public sealed class NotificationBellTests : ComponentTest
{
    private const int Reader = 7;
    private const string Bell = $"[data-testid={TestIds.NotificationBell}]";
    private const string Items = $"[data-testid={TestIds.NotificationItem}]";

    [TestMethod]
    public void TheBellSaysItsUnreadCountInItsNameAndDrawsIt()
    {
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 3, MoreThanCounted: false));
        using var context = CreateContext();

        var bell = context.Render<NotificationBell>();

        Assert.AreEqual("3 unread notifications", bell.Find(Bell).GetAttribute("aria-label"));
        Assert.AreEqual("3", bell.Find($"[data-testid={TestIds.NotificationCount}]").TextContent.Trim());
        Assert.AreEqual("notification-panel", bell.Find(Bell).GetAttribute("popovertarget"));
    }

    [TestMethod]
    public void MoreThanNinetyNineUnreadDrawsNinetyNinePlusAndNoneDrawsNoCount()
    {
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, Notification.BadgeMaxCount, MoreThanCounted: true));
        using var context = CreateContext();
        var many = context.Render<NotificationBell>();
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 0, MoreThanCounted: false));

        var none = context.Render<NotificationBell>();

        Assert.AreEqual("99+", many.Find($"[data-testid={TestIds.NotificationCount}]").TextContent.Trim());
        Assert.AreEqual("More than 99 unread notifications", many.Find(Bell).GetAttribute("aria-label"));
        Assert.IsEmpty(none.FindAll($"[data-testid={TestIds.NotificationCount}]"));
    }

    [TestMethod]
    public void AChangeNamingTheReaderReadsTheCountAgainWithoutAReloadAndOneNamingOthersReadsNothing()
    {
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 2, MoreThanCounted: false));
        using var context = CreateContext();
        var bell = context.Render<NotificationBell>();
        Assert.AreEqual("2 unread notifications", bell.Find(Bell).GetAttribute("aria-label"));

        RequestEvents.PublishNotificationsChanged([Reader + 1, Reader + 2]);
        var readsAfterOthers = Runner.CallsTo<NotificationInbox, NotificationBadgeDto>().Count;
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 1, MoreThanCounted: false));
        RequestEvents.PublishNotificationsChanged([Reader + 1, Reader]);

        bell.WaitForAssertion(() => Assert.AreEqual("1 unread notification", bell.Find(Bell).GetAttribute("aria-label")));
        Assert.AreEqual(1, readsAfterOthers, "Another person's notifications cost this bell nothing.");
        Assert.HasCount(2, Runner.CallsTo<NotificationInbox, NotificationBadgeDto>());
    }

    [TestMethod]
    public void OpeningThePanelListsEachItemAsALinkToItsRequestWithItsTypeStateTitleAndReason()
    {
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 1, MoreThanCounted: false));
        Runner.Answer<NotificationInbox, NotificationListDto>(new NotificationListDto(Reader,
        [
            new NotificationItemDto(12, NotificationType.Rejected, 40, "Storage account stlogs01", Now.AddMinutes(-5), NotificationState.Unread, "<b>Use ZRS</b>"),
            new NotificationItemDto(11, NotificationType.ApprovalNeeded, 41, "Storage account stdata02", Now.AddDays(-2), NotificationState.NoLongerNeedsYou, null),
        ], MoreThanListed: true));
        using var context = CreateContext();
        var bell = context.Render<NotificationBell>();

        bell.Find(Bell).Click();

        var items = bell.FindAll(Items);
        Assert.AreEqual("/requests/40|unread|/requests/41|stale", string.Join('|', items.SelectMany(i => new[] { i.GetAttribute("href"), i.GetAttribute("data-state") })));
        Assert.AreEqual("Rejected|Unread|CR-40 · Storage account stlogs01|<b>Use ZRS</b>|5 min ago", Parts(items[0]));
        Assert.AreEqual("Approval needed|No longer needs you|CR-41 · Storage account stdata02|2 days ago", Parts(items[1]));
        Assert.IsEmpty(bell.FindAll("b"), "A reason is the approver's text, shown as text.");
        Assert.HasCount(1, bell.FindAll($"[data-testid={TestIds.NotificationCapped}]"));
    }

    [TestMethod]
    public void OpeningAnUnreadItemMarksItReadAndOpeningAReadOneRunsNothing()
    {
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 1, MoreThanCounted: false));
        Runner.Answer<NotificationInbox, NotificationListDto>(new NotificationListDto(Reader,
        [
            new NotificationItemDto(12, NotificationType.Approved, 40, "Storage account stlogs01", Now, NotificationState.Unread, null),
            new NotificationItemDto(11, NotificationType.PreviewSucceeded, 40, "Storage account stlogs01", Now, NotificationState.Read, null),
        ], MoreThanListed: false));
        Runner.Complete<NotificationInbox>();
        using var context = CreateContext();
        var bell = context.Render<NotificationBell>();
        bell.Find(Bell).Click();

        bell.FindAll(Items)[0].Click();
        bell.FindAll(Items)[1].Click();

        var marked = Assert.ContainsSingle(Runner.CommandsRunOn<NotificationInbox>());
        Assert.AreEqual(12, marked.Captured.OfType<NotificationItemDto>().Single().NotificationId);
    }

    [TestMethod]
    public void MarkAllReadSendsTheNewestItemShownAndReadsTheListAgain()
    {
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 2, MoreThanCounted: false));
        Runner.Answer<NotificationInbox, NotificationListDto>(new NotificationListDto(Reader,
        [
            new NotificationItemDto(12, NotificationType.Approved, 40, "Storage account stlogs01", Now, NotificationState.Unread, null),
            new NotificationItemDto(9, NotificationType.PreviewFailed, 40, "Storage account stlogs01", Now, NotificationState.Unread, null),
        ], MoreThanListed: false));
        Runner.Complete<NotificationInbox>();
        using var context = CreateContext();
        var bell = context.Render<NotificationBell>();
        bell.Find(Bell).Click();

        bell.Find($"[data-testid={TestIds.NotificationMarkAll}]").Click();

        var command = Assert.ContainsSingle(Runner.CommandsRunOn<NotificationInbox>());
        Assert.AreEqual(12, command.Captured.OfType<NotificationItemDto>().Single().NotificationId);
        Assert.HasCount(2, Runner.CallsTo<NotificationInbox, NotificationListDto>());
    }

    [TestMethod]
    public void ThePanelIsANamedPopoverDialogThatTakesFocusWhenItOpens()
    {
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 0, MoreThanCounted: false));
        using var context = CreateContext();

        var bell = context.Render<NotificationBell>();

        var panel = bell.Find($"[data-testid={TestIds.NotificationPanel}]");
        Assert.AreEqual("notification-panel|dialog|notification-panel-title", $"{panel.Id}|{panel.GetAttribute("role")}|{panel.GetAttribute("aria-labelledby")}");
        Assert.IsTrue(panel.HasAttribute("popover"));
        Assert.IsTrue(bell.Find("#notification-panel-title").HasAttribute("autofocus"));
    }

    [TestMethod]
    public void AClosedBellLetsGoOfTheNotifierAndHearsNothingMore()
    {
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 0, MoreThanCounted: false));
        var before = RequestEvents.SubscriberCount;
        var context = CreateContext();
        context.Render<NotificationBell>();
        var whileOpen = RequestEvents.SubscriberCount;

        context.Dispose();
        RequestEvents.PublishNotificationsChanged([Reader]);

        Assert.AreEqual(before + 1, whileOpen);
        Assert.AreEqual(before, RequestEvents.SubscriberCount);
        Assert.HasCount(1, Runner.CallsTo<NotificationInbox, NotificationBadgeDto>());
    }

    [TestMethod]
    public void ABellWhoseReadIsStillRunningClaimsNoCount()
    {
        var held = new TaskCompletionSource<NotificationBadgeDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        Runner.AnswerWith<NotificationInbox, NotificationBadgeDto>(() => held.Task);
        using var context = CreateContext();

        var bell = context.Render<NotificationBell>();

        Assert.AreEqual("Notifications", bell.Find(Bell).GetAttribute("aria-label"));
        Assert.IsEmpty(bell.FindAll($"[data-testid={TestIds.NotificationCount}]"));
        held.SetResult(new NotificationBadgeDto(Reader, 2, MoreThanCounted: false));
        bell.WaitForAssertion(() => Assert.AreEqual("2 unread notifications", bell.Find(Bell).GetAttribute("aria-label")));
    }

    [TestMethod]
    public void ABellWhoseReadFailedSaysItsCountIsUnavailableAndDrawsNone()
    {
        Runner.Fail<NotificationInbox, NotificationBadgeDto>(new InvalidOperationException("The database is unavailable."));
        using var context = CreateContext();

        var bell = context.Render<NotificationBell>();

        Assert.AreEqual("Notifications, count unavailable", bell.Find(Bell).GetAttribute("aria-label"));
        Assert.IsEmpty(bell.FindAll($"[data-testid={TestIds.NotificationCount}]"));
    }

    [TestMethod]
    public void WhileTheFirstReadRunsAChangeNamingOnlyOthersReadsNothingMore()
    {
        var held = new TaskCompletionSource<NotificationBadgeDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Runner.AnswerWith<NotificationInbox, NotificationBadgeDto>(() =>
            Interlocked.Increment(ref calls) == 1 ? held.Task : Task.FromResult(new NotificationBadgeDto(Reader, 4, MoreThanCounted: false)));
        using var context = CreateContext();
        var bell = context.Render<NotificationBell>();

        RequestEvents.PublishNotificationsChanged([Reader + 1, Reader + 2]);
        WaitForTheDispatcher(bell);
        held.SetResult(new NotificationBadgeDto(Reader, 2, MoreThanCounted: false));

        bell.WaitForAssertion(() => Assert.AreEqual("2 unread notifications", bell.Find(Bell).GetAttribute("aria-label")));
        WaitForTheDispatcher(bell);
        Assert.HasCount(1, Runner.CallsTo<NotificationInbox, NotificationBadgeDto>(), "Another person's notifications cost a bell nothing, even before it knows its reader.");
    }

    [TestMethod]
    public void WhileTheFirstReadRunsAChangeNamingTheReaderReadsOnceMoreAfterIt()
    {
        var held = new TaskCompletionSource<NotificationBadgeDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Runner.AnswerWith<NotificationInbox, NotificationBadgeDto>(() =>
            Interlocked.Increment(ref calls) == 1 ? held.Task : Task.FromResult(new NotificationBadgeDto(Reader, 4, MoreThanCounted: false)));
        using var context = CreateContext();
        var bell = context.Render<NotificationBell>();

        RequestEvents.PublishNotificationsChanged([Reader + 1, Reader]);
        WaitForTheDispatcher(bell);
        held.SetResult(new NotificationBadgeDto(Reader, 2, MoreThanCounted: false));

        bell.WaitForAssertion(() => Assert.AreEqual("4 unread notifications", bell.Find(Bell).GetAttribute("aria-label")));
        Assert.HasCount(2, Runner.CallsTo<NotificationInbox, NotificationBadgeDto>());
    }

    [TestMethod]
    public void AfterAFailedReadNoChangeReadsAgainButOpeningThePanelDoes()
    {
        Runner.Fail<NotificationInbox, NotificationBadgeDto>(new InvalidOperationException("The database is unavailable."));
        using var context = CreateContext();
        var bell = context.Render<NotificationBell>();

        RequestEvents.PublishNotificationsChanged([Reader]);
        RequestEvents.PublishNotificationsChanged([Reader + 1]);
        WaitForTheDispatcher(bell);
        var readsAfterChanges = Runner.CallsTo<NotificationInbox, NotificationBadgeDto>().Count;
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 1, MoreThanCounted: false));
        Runner.Answer<NotificationInbox, NotificationListDto>(new NotificationListDto(Reader, [], MoreThanListed: false));
        bell.Find(Bell).Click();

        bell.WaitForAssertion(() => Assert.AreEqual("1 unread notification", bell.Find(Bell).GetAttribute("aria-label")));
        Assert.AreEqual(1, readsAfterChanges, "A bell that doesn't know its reader can't tell whose change it heard.");
    }

    [TestMethod]
    public void OpeningThePanelReadsTheCountAgain()
    {
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 2, MoreThanCounted: false));
        using var context = CreateContext();
        var bell = context.Render<NotificationBell>();
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 0, MoreThanCounted: false));
        Runner.Answer<NotificationInbox, NotificationListDto>(new NotificationListDto(Reader, [], MoreThanListed: false));

        bell.Find(Bell).Click();

        bell.WaitForAssertion(() => Assert.AreEqual("Notifications, none unread", bell.Find(Bell).GetAttribute("aria-label")));
        Assert.HasCount(2, Runner.CallsTo<NotificationInbox, NotificationBadgeDto>());
    }

    [TestMethod]
    public void APreviewThatDidNotFinishIsListedAsSuchNeverAsFailed()
    {
        Runner.Answer<NotificationInbox, NotificationBadgeDto>(new NotificationBadgeDto(Reader, 1, MoreThanCounted: false));
        Runner.Answer<NotificationInbox, NotificationListDto>(new NotificationListDto(Reader,
            [new NotificationItemDto(9, NotificationType.PreviewNotFinished, 40, "Storage account stlogs01", Now.AddMinutes(-5), NotificationState.Unread, null)],
            MoreThanListed: false));
        using var context = CreateContext();
        var bell = context.Render<NotificationBell>();

        bell.Find(Bell).Click();

        Assert.AreEqual("Preview didn't finish|Unread|CR-40 · Storage account stlogs01|5 min ago", Parts(Assert.ContainsSingle(bell.FindAll(Items))));
    }

    private static string Parts(AngleSharp.Dom.IElement item) =>
        string.Join('|', item.QuerySelectorAll(".item-type, .item-state, .item-title, .item-reason, .item-time").Select(part => part.TextContent.Trim()));
}
