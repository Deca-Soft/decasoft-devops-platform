using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// DOP-213: a storage name Azure has is said under the field before Create, and Create makes no request on it; on a phone the
// request's actions stay in the bar at the bottom of the screen.
public sealed partial class RequestFlowTests
{
    [TestMethod]
    public async Task AStorageNameInUseInAzureIsSaidUnderTheFieldWhenItLosesFocusAndCreateMakesNoRequest()
    {
        var requester = await OpenAsync(DesktopWidth, previews: new ScriptedPreviews());
        AddDevEnvironment();
        await SignInAsync(requester, "requester");
        await GoToAsync(requester, "/requests/new");
        await requester.GetByTestId(TestIds.NewRequestProject).SelectOptionAsync(new SelectOptionValue { Label = "platform" });
        await requester.GetByTestId(TestIds.NewRequestEnvironment).SelectOptionAsync(new SelectOptionValue { Label = $"{DevEnvironment} · Development" });
        await requester.GetByTestId(TestIds.NewRequestBlueprint).SelectOptionAsync(new SelectOptionValue { Label = "Private storage account" });
        var account = requester.Locator("[data-field='accountName'] input");

        await account.FillAsync(ScriptedPreviews.InUseAccount);
        await account.BlurAsync();

        var field = requester.GetByTestId(TestIds.RequestInstanceField);
        await Expect(field).ToContainTextAsync("This name is already in use in Azure. Choose a different one.");
        await requester.GetByTestId(TestIds.NewRequestCreate).ClickAsync();
        await Expect(field).ToContainTextAsync("This name is already in use in Azure. Choose a different one.");
        Assert.AreEqual("/requests/new", new Uri(requester.Url).AbsolutePath);
        var problems = await ScreenChecks.AccessibilityProblemsAsync(requester);
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
        await GoToAsync(requester, "/requests");
        await Expect(requester.GetByTestId(TestIds.RequestListItem).Filter(new() { HasText = ScriptedPreviews.InUseAccount })).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task OnAPhoneADraftsActionsStayInTheBarAtTheBottomOfTheScreen()
    {
        var requester = await OpenAsync(PhoneWidth, previews: new ScriptedPreviews());
        AddDevEnvironment();
        await SignInAsync(requester, "requester");

        await CreateRequestAsync(requester, ScriptedPreviews.FailingAccount);
        await WaitForPreviewAsync(requester);

        var screenHeight = requester.ViewportSize!.Height;
        var bar = await requester.GetByTestId(TestIds.RequestActions).BoundingBoxAsync();
        Assert.IsNotNull(bar);
        Assert.IsTrue(bar.Y + bar.Height <= screenHeight + 1 && bar.Y + bar.Height >= screenHeight - 24, $"The bar ends at {bar.Y + bar.Height} on a {screenHeight} px screen.");
        await Expect(requester.GetByTestId(TestIds.RequestSubmitHint)).ToBeInViewportAsync();
        var header = await requester.GetByTestId(TestIds.RequestHeader).BoundingBoxAsync();
        Assert.IsLessThan(bar.Y, header!.Y, "The header comes first; the bar sits under everything.");
    }
}
