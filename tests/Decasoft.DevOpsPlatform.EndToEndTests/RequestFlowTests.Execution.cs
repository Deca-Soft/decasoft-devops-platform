using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// The Execution page (DOP-193): an approver finds an approved request under Ready to run, marks it as run there, and finds it
// under Executed, verifying, at desktop and phone width.
public sealed partial class RequestFlowTests
{
    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AnApproverMarksAnApprovedRequestAsRunOnTheExecutionPageAndFindsItUnderExecutedVerifying(int width)
    {
        // Held, so the request stays in Run for the page's checks; the host's shutdown then stops the check, which writes nothing.
        var approver = await OpenAsync(width, previews: new ScriptedPreviews { VerificationHeld = new(TaskCreationOptions.RunContinuationsAsynchronously) });
        var (dev, _) = await SeedRequestsAsync();
        await ApproveSeededAsync(dev);
        await SignInAsync(approver, "approver");
        await GoToAsync(approver, "/execution");
        await Expect(approver.GetByTestId(TestIds.LayoutNav).GetByTestId(TestIds.LayoutNavExecution)).ToHaveCountAsync(1);

        await ExecutionItems(approver, TestIds.ExecutionReady).GetByRole(AriaRole.Link).ClickAsync();
        await ExpectStatusAsync(approver, "Approved");
        await approver.GetByTestId(TestIds.RequestMarkRun).ClickAsync();
        await ConfirmRequestDialogAsync(approver, "Mark as run");

        await ExpectStatusAsync(approver, "Run");
        await Expect(ExecutionItems(approver, TestIds.ExecutionVerifying)).ToHaveCountAsync(1);
        await Expect(ExecutionItems(approver, TestIds.ExecutionVerifying)).ToContainTextAsync($"CR-{dev.Id}");
        await Expect(approver.GetByTestId(TestIds.ExecutionReady)).ToHaveCountAsync(0);
        await Expect(approver.GetByTestId(TestIds.RequestRunHistory)).ToContainTextAsync("Version 1 · attempt 1");
        var problems = await ScreenChecks.AccessibilityProblemsAsync(approver);
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
        var stored = Host.Requests.Requests.Single(r => r.Id == dev.Id);
        Assert.AreEqual(ChangeRequestStatus.Run, stored.Status);
        Assert.AreEqual(await UserIdOfAsync(ApproverObjectId), Assert.ContainsSingle(stored.Runs).MarkedByUserId);
    }

    // A Viewer's request scope sees no request (VisibilityTable.RequestRows): no Execution entry, and access denied like My requests.
    [TestMethod]
    public async Task AViewerIsNotOfferedTheExecutionPageAndOpeningItIsDenied()
    {
        var viewer = await OpenAsync(DesktopWidth);
        await ApproveSeededAsync((await SeedRequestsAsync()).Dev);
        await SignInAsync(viewer, "viewer");
        await Expect(NavLink(viewer, "Inventory")).ToBeVisibleAsync();

        await AssertStaysAbsentAsync(viewer.GetByTestId(TestIds.LayoutNav).GetByTestId(TestIds.LayoutNavExecution), TimeSpan.FromSeconds(1));
        await GoToAsync(viewer, "/execution");
        await WaitForPathAsync(viewer, "/access-denied");
        await Expect(viewer.GetByTestId(TestIds.AccessDeniedTitle)).ToBeVisibleAsync();
        await Expect(viewer.GetByTestId(TestIds.ExecutionTitle)).ToHaveCountAsync(0);
    }
}
