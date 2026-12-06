using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
public sealed class ShellTests : BrowserTest
{
    [TestMethod]
    public async Task AtPhoneWidthTheNavIsADrawerAndTheInventoryIsACardList()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, PhoneWidth);

        await Expect(page.GetByTestId(TestIds.LayoutNav)).ToBeHiddenAsync();
        await Expect(page.GetByTestId(TestIds.InventoryGrid)).ToBeHiddenAsync();
        await Expect(page.GetByTestId(TestIds.InventoryCards).GetByRole(AriaRole.Listitem)).ToHaveCountAsync(SeededResources.Length);
        var inventoryLink = page.GetByRole(AriaRole.Link, new() { Name = "Inventory", Exact = true });
        await Expect(inventoryLink).ToBeHiddenAsync();

        await page.GetByTestId(TestIds.LayoutMenuButton).GetByRole(AriaRole.Button).ClickAsync();

        await Expect(inventoryLink).ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task AtDesktopWidthTheNavIsBesideTheContentAndTheInventoryIsAGrid()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);

        await Expect(page.GetByTestId(TestIds.LayoutNav).GetByRole(AriaRole.Link, new() { Name = "Inventory", Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByTestId(TestIds.LayoutMenuButton).GetByRole(AriaRole.Button)).ToBeHiddenAsync();
        await Expect(page.GetByTestId(TestIds.InventoryGrid)).ToBeVisibleAsync();
        await Expect(page.GetByTestId(TestIds.InventoryCards)).ToBeHiddenAsync();
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task HomeInTheNavOpensTheHomePage(int width)
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, width);
        if (IsPhone(page))
        {
            await page.GetByTestId(TestIds.LayoutMenuButton).GetByRole(AriaRole.Button).ClickAsync();
        }

        await page.GetByRole(AriaRole.Link, new() { Name = "Home", Exact = true }).Locator("visible=true").ClickAsync();

        await WaitForPathAsync(page, "/");
        await Expect(page.GetByTestId(TestIds.HomeTitle)).ToBeVisibleAsync();
    }

    [TestMethod]
    [DataRow(Screen.SignedOut)]
    [DataRow(Screen.AccessDenied)]
    public async Task APageWithoutTheSignedInShellNamesNoEnvironment(Screen screen)
    {
        var page = await OpenScreenAsync(screen, DesktopWidth);

        await Expect(page.GetByTestId(TestIds.LayoutEnvironment)).ToHaveCountAsync(0);
        await Expect(page.Locator("body")).Not.ToContainTextAsync("Development", new() { IgnoreCase = true });
    }

    [TestMethod]
    public async Task TheResourcesRegionAndItsCardListHaveDifferentNames()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, PhoneWidth);

        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Resources", Exact = true })).ToHaveCountAsync(1);
        await Expect(page.GetByRole(AriaRole.List, new() { Name = "Resources", Exact = true })).ToHaveCountAsync(0);
        await Expect(page.GetByTestId(TestIds.InventoryCards)).ToHaveAttributeAsync("aria-label", "Resource cards");
    }

    [TestMethod]
    public async Task AFailedLoadIsAnnouncedAsAnAlert()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        Inventory.ListFailure = new TimeoutException("The database did not answer.");

        await page.Locator("fluent-button").Filter(new() { HasText = "Refresh" }).ClickAsync();

        var error = page.GetByTestId(TestIds.InventoryError);
        await Expect(error).ToHaveAttributeAsync("role", "alert");
        await Expect(page.GetByRole(AriaRole.Alert).Filter(new() { HasText = "The inventory couldn't be loaded." })).ToHaveCountAsync(1);
    }

    [TestMethod]
    [DataRow("dark", "rgb(220, 98, 109)")]
    [DataRow("dark-ds", "rgb(220, 98, 109)")]
    [DataRow("light", "rgb(209, 52, 56)")]
    public async Task TheNeedsAttentionBadgeKeepsTheWarningColourAndPaintsOnlyItsIconRed(string theme, string iconFill)
    {
        var page = await OpenScreenAsync(Screen.InventoryAdmin, DesktopWidth);
        await page.EvaluateAsync("theme => { localStorage.setItem('devopsapp:theme', theme); }", theme);
        await page.ReloadAsync();
        await WaitForInventoryRowsAsync(page);
        var badge = page.GetByTestId(TestIds.InventoryNotConfigured);

        await Expect(badge).ToContainTextAsync("Not configured");
        var fill = await badge.Locator("svg").EvaluateAsync<string>("icon => getComputedStyle(icon).fill");

        Assert.AreEqual(iconFill, fill);
        Assert.AreEqual("warning", await badge.GetAttributeAsync("color"));
    }
}
