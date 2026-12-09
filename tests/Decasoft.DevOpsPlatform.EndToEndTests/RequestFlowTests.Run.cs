using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// Mark as run (DOP-190) and the verification after it (DOP-191): the requester, or an approver from the Approvals page, records
// that the approved scripts ran, and the page shows the check, then its result, at desktop and phone width.
public sealed partial class RequestFlowTests
{
    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task TheRequesterMarksTheirApprovedRequestAsRunAndThePageShowsTheVerificationThenVerified(int width)
    {
        var previews = new ScriptedPreviews { VerificationHeld = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var requester = await OpenAsync(width, previews: previews);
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
        await Expect(requester.GetByTestId(TestIds.RequestVerification)).ToContainTextAsync(new Regex("is waiting to start|Checking Azure against what v1 deploys"));
        await Expect(requester.GetByTestId(TestIds.RequestHistory)).ToContainTextAsync("You marked version 1 as run");
        var checkingProblems = await ScreenChecks.AccessibilityProblemsAsync(requester);

        previews.VerificationHeld.SetResult();

        await ExpectStatusAsync(requester, "Verified");
        await Expect(requester.GetByTestId(TestIds.RequestVerification)).ToHaveAttributeAsync("data-status", nameof(VerificationStatus.Verified));
        await Expect(requester.GetByTestId(TestIds.RequestVerification)).ToContainTextAsync("Verified: Azure holds what v1 deploys.");
        await Expect(requester.GetByTestId(TestIds.RequestHistory)).ToContainTextAsync("The verification found no difference");
        var verifiedProblems = await ScreenChecks.AccessibilityProblemsAsync(requester);
        Assert.IsEmpty(dialogProblems, string.Join(Environment.NewLine, dialogProblems));
        Assert.IsEmpty(checkingProblems, string.Join(Environment.NewLine, checkingProblems));
        Assert.IsEmpty(verifiedProblems, string.Join(Environment.NewLine, verifiedProblems));
        var stored = Host.Requests.Requests.Single(r => r.Id == dev.Id);
        var run = Assert.ContainsSingle(stored.Runs);
        var requesterId = await UserIdOfAsync(RequesterObjectId);
        Assert.AreEqual($"{ChangeRequestStatus.Verified}|1|1|{requesterId}", $"{stored.Status}|{run.VersionNumber}|{run.Attempt}|{run.MarkedByUserId}");
        Assert.AreEqual(VerificationStatus.Verified, Assert.ContainsSingle(Host.Requests.Verifications.Verifications).Status);
        Assert.AreEqual(1, Inventory.Audit.Count(e => e.Action == AuditEntry.ChangeRequestMarkedRun && e.ChangeRequestId == dev.Id));
        Assert.AreEqual(requesterId, Inventory.Audit.Single(e => e.Action == AuditEntry.ChangeRequestVerified && e.ChangeRequestId == dev.Id).ActorUserId);
    }

    // DOP-232: with nothing awaiting a decision no request is open, so the first click creates the request pane.
    [TestMethod]
    public async Task WithNothingToDecideTheFirstClickOnARequestReadyToRunOpensIt()
    {
        var approver = await OpenAsync(DesktopWidth);
        var dev = AddDevEnvironment();
        var ready = Seeds.Submitted(Platform, dev, await UserIdOfAsync(RequesterObjectId), "stplatformlogs01", RequestsSeededAt);
        await ApproveSeededAsync(ready);
        await SignInAsync(approver, "approver");
        await GoToAsync(approver, "/approvals");
        await Expect(ReadyToRunItems(approver)).ToHaveCountAsync(1);
        await Expect(approver.GetByTestId(TestIds.RequestStatus)).ToHaveCountAsync(0);

        await ReadyToRunItems(approver).GetByRole(AriaRole.Link).ClickAsync();

        await ExpectStatusAsync(approver, "Approved");
        Assert.EndsWith($"/approvals?request={ready.Id}", approver.Url);
        await Expect(approver.Locator("#blazor-error-ui")).ToBeHiddenAsync();
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AnApproverMarksARequestAsRunFromTheApprovalsPageAndItLeavesTheReadyList(int width)
    {
        // Held, so the request stays in Run for the page's checks; the host's shutdown then stops the check, which writes nothing.
        var approver = await OpenAsync(width, previews: new ScriptedPreviews { VerificationHeld = new(TaskCreationOptions.RunContinuationsAsynchronously) });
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

    [TestMethod]
    public async Task AVerificationThatFindsADifferenceFailsTheRequestAndVerifyAgainQueuesAnother()
    {
        // Held until the dialog closed: a result heard under the open dialog would offer the reload instead.
        var previews = new ScriptedPreviews { VerificationHeld = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var requester = await OpenAsync(DesktopWidth, previews: previews);
        AddDevEnvironment();
        await SignInAsync(requester, "requester");
        await CreateRequestAsync(requester, ScriptedPreviews.DifferingAccount);
        await WaitForPreviewAsync(requester);
        await requester.GetByTestId(TestIds.RequestSubmit).ClickAsync();
        await ExpectStatusAsync(requester, "Awaiting approval");
        var request = Host.Requests.Requests.Single();
        var requestId = request.Id;
        await ApproveSeededAsync(request);
        await GoToAsync(requester, $"/requests/{requestId}");

        await requester.GetByTestId(TestIds.RequestMarkRun).ClickAsync();
        await ConfirmRequestDialogAsync(requester, "Mark as run");
        await ExpectStatusAsync(requester, "Run");
        previews.VerificationHeld.SetResult();

        await ExpectStatusAsync(requester, "Failed");
        await Expect(requester.GetByTestId(TestIds.RequestVerificationChanges)).ToContainTextAsync("differs: properties.minimumTlsVersion (changed)");
        var problems = await ScreenChecks.AccessibilityProblemsAsync(requester);
        await requester.GetByTestId(TestIds.RequestVerifyAgain).ClickAsync();
        await Expect(requester.GetByTestId(TestIds.RequestNotice)).ToHaveTextAsync("Verification queued.");
        await Expect(requester.GetByTestId(TestIds.RequestVerification)).ToHaveAttributeAsync("data-status", nameof(VerificationStatus.Differences));
        await ExpectStatusAsync(requester, "Failed");
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
        Assert.HasCount(2, Host.Requests.Verifications.Verifications);
    }
}
