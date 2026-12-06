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
