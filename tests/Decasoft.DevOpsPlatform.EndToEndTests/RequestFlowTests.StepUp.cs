using System.Web;
using Decasoft.DevOpsPlatform.Web.UI;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// DOP-43: Approve asks for a fresh sign-in with a second factor every time, whatever the session's age.
public sealed partial class RequestFlowTests
{
    [TestMethod]
    public async Task ApprovingRightAfterSigningInStillSendsTheApproverToTheProviderAndRecordsTheApprovalOnReturn()
    {
        var approver = await OpenAsync(DesktopWidth);
        var (dev, _) = await SeedRequestsAsync();
        await SignInAsync(approver, "approver");
        await GoToAsync(approver, $"/requests/{dev.Id}");

        await approver.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(approver, "Approve v1");
        var challenge = HttpUtility.ParseQueryString(new Uri(await Provider.VerifyAsync(approver, Host.Root, "approver")).Query);
        await ExpectStatusAsync(approver, "Awaiting approval");
        await ConfirmRequestDialogAsync(approver, "Approve v1");

        await ExpectStatusAsync(approver, "Approved");
        Assert.AreEqual("login|0", $"{challenge["prompt"]}|{challenge["max_age"]}");
    }

    [TestMethod]
    public async Task AVerificationWithoutASecondFactorApprovesNothingSaysWhyAndVerifiesAgainOnlyWhenAsked()
    {
        var approver = await OpenAsync(DesktopWidth);
        var (dev, _) = await SeedRequestsAsync();
        await SignInAsync(approver, "approver");
        await GoToAsync(approver, $"/requests/{dev.Id}");
        await approver.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(approver, "Approve v1");
        await Provider.VerifyAsync(approver, Host.Root, "approver", secondFactor: false);

        await ConfirmRequestDialogAsync(approver, "Approve v1");

        await Expect(approver.GetByTestId(TestIds.RequestError)).ToContainTextAsync("ask an Admin to require MFA");
        Assert.DoesNotContain(StepUpLink.OutcomeParameter + "=", approver.Url, "A reload repeats nothing.");
        Assert.AreEqual("Submitted", Host.Requests.Requests.Single(r => r.Id == dev.Id).Status.ToString());
        await approver.GetByTestId(TestIds.RequestStepUpAgain).ClickAsync();
        await Provider.VerifyAsync(approver, Host.Root, "approver");
        await ConfirmRequestDialogAsync(approver, "Approve v1");
        await ExpectStatusAsync(approver, "Approved");
    }

    [TestMethod]
    public async Task AVerificationOlderThanFiveMinutesSendsTheApproverToVerifyAgain()
    {
        var approver = await OpenAsync(DesktopWidth);
        var (dev, _) = await SeedRequestsAsync();
        await SignInAsync(approver, "approver");
        await GoToAsync(approver, $"/requests/{dev.Id}");
        await approver.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(approver, "Approve v1");
        await Provider.VerifyAsync(approver, Host.Root, "approver");

        Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await ConfirmRequestDialogAsync(approver, "Approve v1");
        await Provider.VerifyAsync(approver, Host.Root, "approver");
        Assert.AreEqual("Submitted", Host.Requests.Requests.Single(r => r.Id == dev.Id).Status.ToString(), "The expired verification approved nothing.");
        await ConfirmRequestDialogAsync(approver, "Approve v1");

        await ExpectStatusAsync(approver, "Approved");
    }

    [TestMethod]
    public async Task AVerificationAsAnotherAccountApprovesNothingAndTheApproverStaysSignedIn()
    {
        var approver = await OpenAsync(DesktopWidth);
        var (dev, _) = await SeedRequestsAsync();
        await SignInAsync(approver, "approver");
        await GoToAsync(approver, $"/requests/{dev.Id}");

        await approver.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(approver, "Approve v1");
        await Provider.VerifyAsync(approver, Host.Root, "admin");

        await Expect(approver.GetByTestId(TestIds.RequestError)).ToContainTextAsync("verification");
        await ExpectStatusAsync(approver, "Awaiting approval");
        await Expect(approver.GetByTestId(TestIds.RequestApprove)).ToBeVisibleAsync();
        Assert.AreEqual("Submitted", Host.Requests.Requests.Single(r => r.Id == dev.Id).Status.ToString());
    }
}
