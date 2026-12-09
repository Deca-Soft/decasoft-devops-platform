using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// The bell (DOP-134): what one person's command puts in another's bell, without a reload.
public sealed partial class RequestFlowTests
{
    [TestMethod]
    public async Task TheApproversBellCountsASubmissionFromAnotherBrowserAndItsItemOpensTheRequest()
    {
        var requester = await OpenAsync(DesktopWidth, previews: new ScriptedPreviews());
        AddDevEnvironment();
        var approver = await OpenAnotherBrowserAsync(DesktopWidth);
        await SignInAsync(approver, "approver");
        await GoToAsync(approver, "/approvals");
        await Expect(approver.GetByTestId(TestIds.NotificationBell)).ToHaveAttributeAsync("aria-label", "Notifications, none unread");
        await SignInAsync(requester, "requester");
        await CreateRequestAsync(requester, "stbellpush01");
        await WaitForPreviewAsync(requester);
        var requestPath = new Uri(requester.Url).AbsolutePath;
        await approver.EvaluateAsync("() => window.e2eSamePage = true");
        var clockBefore = Clock.GetUtcNow();

        await requester.GetByTestId(TestIds.RequestSubmit).ClickAsync();
        await ExpectStatusAsync(requester, "Awaiting approval");

        await Expect(approver.GetByTestId(TestIds.NotificationBell)).ToHaveAttributeAsync("aria-label", "1 unread notification");
        await Expect(approver.GetByTestId(TestIds.NotificationCount)).ToHaveTextAsync("1");
        Assert.IsTrue(await approver.EvaluateAsync<bool>("() => window.e2eSamePage === true"), "The count came into the open page, not a reloaded one.");
        Assert.AreEqual(clockBefore, Clock.GetUtcNow(), "No timer of the page could have fired.");
        await OpenNotificationsAsync(approver);
        var item = approver.GetByTestId(TestIds.NotificationItem);
        await Expect(item).ToHaveCountAsync(1);
        await Expect(item).ToContainTextAsync("Approval needed");
        await Expect(item).ToContainTextAsync("stbellpush01");
        await item.ClickAsync();
        await approver.WaitForURLAsync(url => new Uri(url).AbsolutePath == requestPath);
        await ExpectStatusAsync(approver, "Awaiting approval");
        await Expect(approver.GetByTestId(TestIds.NotificationBell)).ToHaveAttributeAsync("aria-label", "Notifications, none unread");
        await Expect(approver.GetByTestId(TestIds.NotificationPanel)).ToBeHiddenAsync();
    }

    [TestMethod]
    public async Task TheRequestersBellSaysApprovedOnceTheApproverApprovesInAnotherBrowser()
    {
        var requester = await OpenAsync(DesktopWidth);
        var (dev, _) = await SeedRequestsAsync();
        await SignInAsync(requester, "requester");
        await GoToAsync(requester, "/requests");
        await Expect(requester.GetByTestId(TestIds.NotificationBell)).ToHaveAttributeAsync("aria-label", "Notifications, none unread");
        await requester.EvaluateAsync("() => window.e2eSamePage = true");

        var approver = await OpenAnotherBrowserAsync(DesktopWidth);
        await SignInAsync(approver, "approver");
        await GoToAsync(approver, $"/requests/{dev.Id}");
        await ApproveThroughStepUpAsync(approver, "approver");
        await ExpectStatusAsync(approver, "Approved");

        await Expect(requester.GetByTestId(TestIds.NotificationBell)).ToHaveAttributeAsync("aria-label", "1 unread notification");
        Assert.IsTrue(await requester.EvaluateAsync<bool>("() => window.e2eSamePage === true"), "The count came into the open page, not a reloaded one.");
        await OpenNotificationsAsync(requester);
        var item = requester.GetByTestId(TestIds.NotificationItem);
        await Expect(item).ToContainTextAsync("Approved");
        await Expect(item).ToContainTextAsync("stplatformlogs01");
        await Expect(item).ToHaveAttributeAsync("href", new Regex($"/requests/{dev.Id}$"));
    }

    [TestMethod]
    public async Task OnceOneApproverApprovesBothApproversBellsDropToNoneUnreadWithoutAReload()
    {
        var requester = await OpenAsync(DesktopWidth, previews: new ScriptedPreviews());
        AddDevEnvironment();
        var approver = await OpenAnotherBrowserAsync(DesktopWidth);
        await SignInAsync(approver, "approver");
        var admin = await OpenAnotherBrowserAsync(DesktopWidth);
        await SignInAsync(admin, "admin");
        await SignInAsync(requester, "requester");
        await CreateRequestAsync(requester, "stbellboth01");
        await WaitForPreviewAsync(requester);
        await requester.GetByTestId(TestIds.RequestSubmit).ClickAsync();
        await ExpectStatusAsync(requester, "Awaiting approval");
        await GoToAsync(approver, new Uri(requester.Url).AbsolutePath);
        await GoToAsync(admin, "/approvals");
        await Expect(approver.GetByTestId(TestIds.NotificationBell)).ToHaveAttributeAsync("aria-label", "1 unread notification");
        await Expect(admin.GetByTestId(TestIds.NotificationBell)).ToHaveAttributeAsync("aria-label", "1 unread notification");
        await admin.EvaluateAsync("() => window.e2eSamePage = true");
        await approver.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(approver, "Approve v1");
        // The step-up verification (DOP-43) loads the decider's page again before the approval: it is marked once back.
        await Provider.VerifyAsync(approver, Host.Root, "approver");
        await approver.EvaluateAsync("() => window.e2eSamePage = true");

        await ConfirmRequestDialogAsync(approver, "Approve v1");
        await ExpectStatusAsync(approver, "Approved");

        await Expect(approver.GetByTestId(TestIds.NotificationBell)).ToHaveAttributeAsync("aria-label", "Notifications, none unread");
        await Expect(admin.GetByTestId(TestIds.NotificationBell)).ToHaveAttributeAsync("aria-label", "Notifications, none unread");
        Assert.IsTrue(await approver.EvaluateAsync<bool>("() => window.e2eSamePage === true"), "The decider's count dropped in the open page, not a reloaded one.");
        Assert.IsTrue(await admin.EvaluateAsync<bool>("() => window.e2eSamePage === true"), "The other approver's count dropped in the open page, not a reloaded one.");
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task TheKeyboardOpensThePanelIntoItsHeadingAndEscapeReturnsToTheBell(int width)
    {
        var page = await OpenScreenAsync(Screen.Approvals, width);
        var bell = page.GetByTestId(TestIds.NotificationBell);

        await bell.FocusAsync();
        await page.Keyboard.PressAsync("Enter");

        await Expect(page.GetByTestId(TestIds.NotificationPanel)).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Notifications", Exact = true })).ToBeFocusedAsync();
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Notifications" })).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.GetByTestId(TestIds.NotificationPanel)).ToBeHiddenAsync();
        await Expect(bell).ToBeFocusedAsync();
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("dark-ds")]
    [DataRow("light")]
    public async Task TheOpenPanelHasNoWcag21AaViolationsInEachTheme(string theme)
    {
        var page = await OpenScreenAsync(Screen.Notifications, DesktopWidth);
        await page.EvaluateAsync("theme => { localStorage.setItem('devopsapp:theme', theme); }", theme);
        await page.ReloadAsync();
        await Expect(page.GetByTestId(TestIds.NotificationCount)).ToHaveTextAsync("1");
        await OpenNotificationsAsync(page);
        await Expect(page.GetByTestId(TestIds.NotificationItem)).ToHaveCountAsync(2);

        var problems = await ScreenChecks.AccessibilityProblemsAsync(page);

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public async Task AtPhoneWidthThePanelTakesThePagesWholeWidth()
    {
        var page = await OpenScreenAsync(Screen.Notifications, PhoneWidth);

        var panel = await page.GetByTestId(TestIds.NotificationPanel).BoundingBoxAsync();
        var pageWidth = await page.EvaluateAsync<double>("() => document.documentElement.clientWidth");

        Assert.IsNotNull(panel);
        Assert.AreEqual($"0|{pageWidth:0}", $"{panel.X:0}|{panel.Width:0}");
    }
}
