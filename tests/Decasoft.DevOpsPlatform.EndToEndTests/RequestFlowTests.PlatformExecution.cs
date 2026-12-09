using Decasoft.DevOpsPlatform.Application.Settings;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Settings;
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

    [TestMethod]
    public async Task AnAdminWhoApprovedPressesRunVerifiesWithTheProviderAndThePlatformDeploysAndChecksTheVersion()
    {
        var previews = new ScriptedPreviews();
        var admin = await OpenAsync(DesktopWidth, previews: previews);
        var (dev, _) = await SeedRequestsAsync();
        Host.Settings.Add(PlatformSetting.Create(0, PlatformSettingDefinitions.PlatformExecution.Name, "true", 1, DateTimeOffset.UtcNow.AddDays(-1)));
        await SignInAsync(admin, "admin");
        await GoToAsync(admin, $"/requests/{dev.Id}");
        await ApproveThroughStepUpAsync(admin, "admin");
        await ExpectStatusAsync(admin, "Approved");
        var approvedHash = Host.Requests.Requests.Single(r => r.Id == dev.Id).LatestBundleHash;

        await admin.GetByTestId(TestIds.RequestPlatformRun).ClickAsync();
        await ConfirmRequestDialogAsync(admin, "Run");
        await Provider.VerifyAsync(admin, Host.Root, "admin");
        await Expect(RequestDialog(admin)).ToContainTextAsync("You're back from Microsoft. Confirm to run.");
        await ConfirmRequestDialogAsync(admin, "Run");

        await ExpectStatusAsync(admin, "Verified");
        Assert.AreEqual(approvedHash, Assert.ContainsSingle(Host.Executor.Deployed));
        var history = admin.GetByTestId(TestIds.RequestHistory);
        await Expect(history).ToContainTextAsync("You started a platform run of version 1");
        await Expect(history).ToContainTextAsync("Azure finished the platform's deployment of version 1");
        await Expect(admin.GetByTestId(TestIds.RequestRunHistory)).ToContainTextAsync("Run by the platform: you pressed Run");
        Assert.AreEqual(ChangeRequestRunKind.Platform, Assert.ContainsSingle(Host.Requests.Requests.Single(r => r.Id == dev.Id).Runs).Kind);
        var problems = await ScreenChecks.AccessibilityProblemsAsync(admin);
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }
}
