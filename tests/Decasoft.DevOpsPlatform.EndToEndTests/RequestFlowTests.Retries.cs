using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// Recovering a failed run (DOP-192): the requester retries the same version and the page offers Mark as run again.
public sealed partial class RequestFlowTests
{
    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task TheRequesterRetriesAFailedRequestAndThePageShowsItReadyToRunAgain(int width)
    {
        var requester = await OpenAsync(width);
        var (dev, _) = await SeedRequestsAsync();
        await FailedSeededAsync(dev);
        await SignInAsync(requester, "requester");
        await GoToAsync(requester, $"/requests/{dev.Id}");
        await ExpectStatusAsync(requester, "Failed");
        await Expect(requester.GetByTestId(TestIds.RequestFixVersion)).ToBeVisibleAsync();
        var failedProblems = await ScreenChecks.AccessibilityProblemsAsync(requester);

        await requester.GetByTestId(TestIds.RequestRetry).ClickAsync();
        await Expect(RequestDialog(requester).GetByTestId(TestIds.RequestDialog)).ToContainTextAsync("approved again with no new approval");
        await ConfirmRequestDialogAsync(requester, "Retry");

        await ExpectStatusAsync(requester, "Approved");
        await Expect(requester.GetByTestId(TestIds.RequestNotice)).ToHaveTextAsync("Ready to run again.");
        await Expect(requester.GetByTestId(TestIds.RequestMarkRun)).ToBeVisibleAsync();
        await Expect(requester.GetByTestId(TestIds.RequestRetry)).ToHaveCountAsync(0);
        await Expect(requester.GetByTestId(TestIds.RequestHistory)).ToContainTextAsync("You retried version 1");
        var readyProblems = await ScreenChecks.AccessibilityProblemsAsync(requester);
        Assert.IsEmpty(failedProblems, string.Join(Environment.NewLine, failedProblems));
        Assert.IsEmpty(readyProblems, string.Join(Environment.NewLine, readyProblems));
        var stored = Host.Requests.Requests.Single(r => r.Id == dev.Id);
        Assert.AreEqual($"{ChangeRequestStatus.Approved}|2", $"{stored.Status}|{stored.LatestVersionRuns}");
        Assert.AreEqual("1:True;2:False", string.Join(';', stored.Runs.OrderBy(r => r.Attempt).Select(r => $"{r.Attempt}:{r.MarkedAtUtc is not null}")));
        Assert.AreEqual(1, Inventory.Audit.Count(e => e.Action == AuditEntry.ChangeRequestRetried && e.ChangeRequestId == dev.Id));
    }
}
