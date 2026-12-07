using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// The request pages through the browser (DOP-101): two or three of the provider's people, one host, the scripted what-if.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class RequestFlowTests : BrowserTest
{
    [TestMethod]
    public async Task ARequesterCreatesPreviewsAndSubmitsAnApproverApprovesAndANewVersionSupersedesTheApproval()
    {
        var requester = await OpenAsync(DesktopWidth, previews: new ScriptedPreviews());
        AddDevEnvironment();
        await SignInAsync(requester, "requester");

        await CreateRequestAsync(requester, "stflowtest01");
        await WaitForPreviewAsync(requester);
        await Expect(requester.GetByTestId(TestIds.RequestChanges)).ToContainTextAsync("storageAccounts/stflowtest01");
        await Expect(requester.GetByTestId(TestIds.RequestApprove)).ToHaveCountAsync(0);
        await requester.GetByTestId(TestIds.RequestSubmit).ClickAsync();
        await ExpectStatusAsync(requester, "Awaiting approval");

        var approver = await OpenAnotherBrowserAsync(DesktopWidth);
        await SignInAsync(approver, "approver");
        await GoToAsync(approver, "/approvals");
        await Expect(approver.GetByTestId(TestIds.RequestListItem)).ToContainTextAsync("stflowtest01");
        await Expect(approver.GetByTestId(TestIds.RequestNoAiCheck)).ToBeVisibleAsync();
        await approver.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(approver, "Approve v1");
        await ExpectStatusAsync(approver, "Approved");
        await Expect(approver.GetByTestId(TestIds.ApprovalsEmpty)).ToBeVisibleAsync();

        await requester.ReloadAsync();
        await ExpectStatusAsync(requester, "Approved");
        await requester.GetByTestId(TestIds.RequestEditParameters).ClickAsync();
        await requester.Locator("select[data-field='sku']").SelectOptionAsync("Standard_ZRS");
        await requester.GetByTestId(TestIds.RequestSaveVersion).ClickAsync();
        await WaitForPreviewAsync(requester);
        await Expect(requester.GetByTestId(TestIds.RequestVersions).GetByRole(AriaRole.Listitem)).ToHaveTextAsync(["v1 · superseded", "v2 · current"]);
        await Expect(requester.GetByTestId(TestIds.RequestSuperseded)).ToContainTextAsync("that approval no longer applies");
    }

    [TestMethod]
    public async Task AProductionChangeSaysOneOfTwoAfterTheFirstApprovalAndIsApprovedByASecondApprover()
    {
        var approver = await OpenAsync(DesktopWidth);
        var (_, production) = await SeedRequestsAsync();
        await SignInAsync(approver, "approver");
        await GoToAsync(approver, $"/requests/{production.Id}");
        await Expect(approver.GetByTestId(TestIds.RequestProduction)).ToBeVisibleAsync();

        await approver.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(approver, "Approve v1");

        await ExpectStatusAsync(approver, "1 of 2 approvals");
        await Expect(approver.GetByTestId(TestIds.RequestApprovals)).ToContainTextAsync("1 of 2 approvals");
        await Expect(approver.GetByTestId(TestIds.RequestApprove)).ToHaveCountAsync(0);

        var admin = await OpenAnotherBrowserAsync(DesktopWidth);
        await SignInAsync(admin, "admin");
        await GoToAsync(admin, $"/requests/{production.Id}");
        await ExpectStatusAsync(admin, "1 of 2 approvals");
        await admin.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(admin, "Approve v1");
        await ExpectStatusAsync(admin, "Approved");
        await Expect(admin.GetByTestId(TestIds.RequestApprovals)).ToContainTextAsync("2 of 2 approvals");
    }

    [TestMethod]
    public async Task ATabThatShowsAnOlderStateOfTheRequestIsToldToReloadInsteadOfDeciding()
    {
        var first = await OpenAsync(DesktopWidth);
        var (dev, _) = await SeedRequestsAsync();
        await SignInAsync(first, "approver");
        await GoToAsync(first, $"/requests/{dev.Id}");
        var second = await NewTabAsync();
        await GoToAsync(second, $"/requests/{dev.Id}");
        await Expect(second.GetByTestId(TestIds.RequestApprove)).ToBeVisibleAsync();

        await first.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(first, "Approve v1");
        await ExpectStatusAsync(first, "Approved");
        await second.GetByTestId(TestIds.RequestReject).ClickAsync();
        await RequestDialog(second).GetByTestId(TestIds.RequestDialogReason).FillAsync("Use Standard_ZRS.");
        await ConfirmRequestDialogAsync(second, "Reject request");

        await Expect(second.GetByTestId(TestIds.RequestStale)).ToContainTextAsync(DomainErrorTranslator.ChangedElsewhere);
        await second.GetByTestId(TestIds.RequestReload).ClickAsync();
        await ExpectStatusAsync(second, "Approved");
        Assert.AreEqual("Approved", Host.Requests.Requests.Single(r => r.Id == dev.Id).Status.ToString(), "The stale tab's rejection must not have been recorded.");
    }

    [TestMethod]
    public async Task APreviewThatAzureRefusesSaysSoAndOffersNoSubmit()
    {
        var requester = await OpenAsync(DesktopWidth, previews: new ScriptedPreviews());
        AddDevEnvironment();
        await SignInAsync(requester, "requester");

        await CreateRequestAsync(requester, ScriptedPreviews.FailingAccount);
        await WaitForPreviewAsync(requester);

        await Expect(requester.GetByTestId(TestIds.RequestPreviewFailed)).ToContainTextAsync("InvalidTemplateDeployment");
        await Expect(requester.GetByTestId(TestIds.RequestSubmit)).ToHaveCountAsync(0);
        await Expect(requester.GetByTestId(TestIds.RequestPreviewAgain)).ToBeVisibleAsync();
    }

    private async Task CreateRequestAsync(IPage page, string accountName)
    {
        await GoToAsync(page, "/requests/new");
        await page.GetByTestId(TestIds.NewRequestProject).SelectOptionAsync(new SelectOptionValue { Label = "platform" });
        await page.GetByTestId(TestIds.NewRequestEnvironment).SelectOptionAsync(new SelectOptionValue { Label = $"{DevEnvironment} · Development" });
        var account = page.Locator("[data-field='accountName'] input");
        await account.FillAsync(accountName);
        await account.BlurAsync();
        await page.GetByTestId(TestIds.NewRequestCreate).ClickAsync();
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath.StartsWith("/requests/", StringComparison.Ordinal) && !url.EndsWith("/new", StringComparison.Ordinal));
    }
}
