using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// Mark as run (DOP-190): the requester, or an approver from the Approvals page, records that the approved scripts ran, at desktop and phone width.
public sealed partial class RequestFlowTests
{
    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task TheRequesterMarksTheirApprovedRequestAsRunAndThePageShowsRun(int width)
    {
        var requester = await OpenAsync(width);
        var (dev, _) = await SeedRequestsAsync();
        await ApproveSeededAsync(dev);
        await SignInAsync(requester, "requester");
        await GoToAsync(requester, $"/requests/{dev.Id}");
        await ExpectStatusAsync(requester, "Approved");

        await requester.GetByTestId(TestIds.RequestMarkRun).ClickAsync();
        await Expect(RequestDialog(requester).GetByTestId(TestIds.RequestDialog)).ToContainTextAsync("can't confirm that the approved scripts are what ran");
        var dialogProblems = await ScreenChecks.AccessibilityProblemsAsync(requester);
        await ConfirmRequestDialogAsync(requester, "Mark as run");

        await ExpectStatusAsync(requester, "Run");
        await Expect(requester.GetByTestId(TestIds.RequestMarkRun)).ToHaveCountAsync(0);
        await Expect(requester.GetByTestId(TestIds.RequestRun)).ToContainTextAsync("Version 1 was marked as run");
        await Expect(requester.GetByTestId(TestIds.RequestHistory)).ToContainTextAsync("You marked version 1 as run");
        var pageProblems = await ScreenChecks.AccessibilityProblemsAsync(requester);
        Assert.IsEmpty(dialogProblems, string.Join(Environment.NewLine, dialogProblems));
        Assert.IsEmpty(pageProblems, string.Join(Environment.NewLine, pageProblems));
        var stored = Host.Requests.Requests.Single(r => r.Id == dev.Id);
        var run = Assert.ContainsSingle(stored.Runs);
        Assert.AreEqual($"{ChangeRequestStatus.Run}|1|1|{await UserIdOfAsync(RequesterObjectId)}", $"{stored.Status}|{run.VersionNumber}|{run.Attempt}|{run.MarkedByUserId}");
        Assert.AreEqual(1, Inventory.Audit.Count(e => e.Action == AuditEntry.ChangeRequestMarkedRun && e.ChangeRequestId == dev.Id));
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AnApproverMarksARequestAsRunFromTheApprovalsPageAndItLeavesTheReadyList(int width)
    {
        var approver = await OpenAsync(width);
        var (dev, _) = await SeedRequestsAsync();
        await ApproveSeededAsync(dev);
        await SignInAsync(approver, "approver");
        await GoToAsync(approver, "/approvals");

        await ReadyToRunItems(approver).GetByRole(AriaRole.Link).ClickAsync();
        await ExpectStatusAsync(approver, "Approved");
        await approver.GetByTestId(TestIds.RequestMarkRun).ClickAsync();
        await ConfirmRequestDialogAsync(approver, "Mark as run");

        await ExpectStatusAsync(approver, "Run");
        await Expect(approver.GetByTestId(TestIds.ApprovalsRunEmpty)).ToBeVisibleAsync();
        await Expect(ReadyToRunItems(approver)).ToHaveCountAsync(0);
        var problems = await ScreenChecks.AccessibilityProblemsAsync(approver);
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
        Assert.AreEqual(ChangeRequestStatus.Run, Host.Requests.Requests.Single(r => r.Id == dev.Id).Status);
        Assert.AreEqual(await UserIdOfAsync(ApproverObjectId), Assert.ContainsSingle(Host.Requests.Requests.Single(r => r.Id == dev.Id).Runs).MarkedByUserId);
    }
}
