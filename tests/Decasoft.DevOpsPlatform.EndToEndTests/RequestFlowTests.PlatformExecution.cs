using Decasoft.DevOpsPlatform.Application.Settings;
using Decasoft.DevOpsPlatform.Web.UI;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// DOP-170: the Admin's platform execution switch, off on a new installation, turned on with a reason after a fresh verification.
public sealed partial class RequestFlowTests
{
    [TestMethod]
    public async Task AnAdminTurnsPlatformExecutionOnWithAReasonAfterVerifyingWithTheProvider()
    {
        var admin = await OpenAsync(DesktopWidth);
        await SignInAsync(admin, "admin");
        await GoToAsync(admin, "/settings");
        var execution = admin.GetByTestId(TestIds.SettingsExecution);
        await Expect(execution).ToHaveAttributeAsync("data-on", "false");

        await admin.GetByTestId(TestIds.SettingsExecutionToggle).ClickAsync();
        await RequestDialog(admin).GetByTestId(TestIds.RequestDialogReason).FillAsync("The first deploy runs through the platform.");
        await ConfirmRequestDialogAsync(admin, "Turn on");
        await Provider.VerifyAsync(admin, Host.Root, "admin");
        await RequestDialog(admin).GetByTestId(TestIds.RequestDialogReason).FillAsync("The first deploy runs through the platform.");
        await ConfirmRequestDialogAsync(admin, "Turn on");

        await Expect(execution).ToHaveAttributeAsync("data-on", "true");
        Assert.AreEqual("true", await Host.Settings.GetAsync(PlatformSettingDefinitions.PlatformExecution.Name, s => s.ValueJson, CancellationToken.None));
    }

    [TestMethod]
    public async Task WhilePlatformExecutionIsOffAnApprovedRequestOffersNoRunEvenToTheAdminWhoApprovedIt()
    {
        var admin = await OpenAsync(DesktopWidth);
        var (dev, _) = await SeedRequestsAsync();
        await SignInAsync(admin, "admin");
        await GoToAsync(admin, $"/requests/{dev.Id}");
        await admin.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(admin, "Approve v1");
        await Provider.VerifyAsync(admin, Host.Root, "admin");
        await ConfirmRequestDialogAsync(admin, "Approve v1");
        await ExpectStatusAsync(admin, "Approved");

        await Expect(admin.GetByTestId(TestIds.RequestMarkRun)).ToBeVisibleAsync();
        await Expect(admin.GetByTestId(TestIds.RequestPlatformRun)).ToHaveCountAsync(0);
    }
}
