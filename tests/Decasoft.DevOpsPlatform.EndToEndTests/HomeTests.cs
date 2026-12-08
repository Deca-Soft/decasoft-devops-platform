using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class HomeTests : BrowserTest
{
    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AnApproversHomeOpensTheOldestRequestAwaitingTheirDecision(int width)
    {
        var page = await OpenScreenAsync(Screen.HomeApprover, width);

        await DecideItems(page).First.GetByRole(AriaRole.Link).ClickAsync();

        await WaitForPathAsync(page, "/requests/1");
        await Expect(page.GetByTestId(TestIds.RequestTitle)).ToBeVisibleAsync();
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AViewersHomeShowsNoRequestSectionsAndOffersOnlyTheInventory(int width)
    {
        var page = await OpenScreenAsync(Screen.HomeViewer, width);

        await Expect(page.GetByTestId(TestIds.HomeWaiting)).ToHaveCountAsync(0);
        await Expect(page.GetByTestId(TestIds.HomeActivity)).ToHaveCountAsync(0);
        var actions = page.GetByTestId(TestIds.HomeQuickActions).GetByRole(AriaRole.Link);
        await Expect(actions).ToHaveCountAsync(1);
        await Expect(actions).ToHaveTextAsync("Inventory");
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task ARequestersHomeLabelsTheDraftWhosePreviewFailedAndTheOtherNotSubmitted(int width)
    {
        var page = await OpenScreenAsync(Screen.HomeRequester, width);

        await Expect(MineItems(page).Nth(0)).ToContainTextAsync("stplatformdraft04");
        await Expect(MineItems(page).Nth(0)).ToContainTextAsync("Preview failed");
        await Expect(MineItems(page).Nth(1)).ToContainTextAsync("stplatformdraft03");
        await Expect(MineItems(page).Nth(1)).ToContainTextAsync("Not submitted");
    }

    // With nothing else on the page, one action spanning the content would read as a banner.
    [TestMethod]
    public async Task OnADesktopAViewersOneActionKeepsToItsLabel()
    {
        var page = await OpenScreenAsync(Screen.HomeViewer, DesktopWidth);

        var action = await page.GetByTestId(TestIds.HomeQuickActions).GetByRole(AriaRole.Link).BoundingBoxAsync()
            ?? throw new InvalidOperationException("The action is not rendered.");

        Assert.IsLessThan(DesktopWidth / 4f, action.Width);
    }
}
