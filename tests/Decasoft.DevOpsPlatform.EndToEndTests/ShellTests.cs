using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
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
    public async Task TheMenuButtonSaysWhetherTheDrawerIsOpenAndWhichDrawerItControls()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, PhoneWidth);
        var button = page.GetByTestId(TestIds.LayoutMenuButton).GetByRole(AriaRole.Button);
        var navLink = NavLink(page, "Home").Locator("visible=true");
        await Expect(button).ToHaveAttributeAsync("aria-expanded", "false");
        var drawerId = await button.GetAttributeAsync("aria-controls");
        Assert.IsFalse(string.IsNullOrEmpty(drawerId), "The menu button names no drawer.");
        await Expect(page.Locator($"[id='{drawerId}']")).ToHaveCountAsync(1);

        await button.ClickAsync();
        await Expect(navLink).ToBeVisibleAsync();
        await Expect(button).ToHaveAttributeAsync("aria-expanded", "true");

        await page.Keyboard.PressAsync("Escape");
        await Expect(navLink).ToHaveCountAsync(0);
        await Expect(button).ToHaveAttributeAsync("aria-expanded", "false");

        await button.ClickAsync();
        await Expect(button).ToHaveAttributeAsync("aria-expanded", "true");
        await navLink.ClickAsync();
        await WaitForPathAsync(page, "/");
        await Expect(button).ToHaveAttributeAsync("aria-expanded", "false");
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

        await NavLink(page, "Home").Locator("visible=true").ClickAsync();

        await WaitForPathAsync(page, "/");
        await Expect(page.GetByTestId(TestIds.HomeTitle)).ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task HomeInTheInventoryBreadcrumbOpensTheHomePage()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        var breadcrumb = page.GetByTestId(TestIds.InventoryBreadcrumb);
        await Expect(breadcrumb.Locator("[aria-current='page']")).ToHaveTextAsync("Inventory");

        await breadcrumb.GetByRole(AriaRole.Link, new() { Name = "Home", Exact = true }).ClickAsync();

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

    [TestMethod]
    [DataRow("dark", "rgb(65, 18, 0)", "rgb(250, 160, 107)", "rgb(218, 59, 1)")]
    [DataRow("dark-ds", "rgb(58, 46, 33)", "rgb(224, 146, 71)", "rgb(133, 90, 47)")]
    public async Task TheWarningBadgeTakesTheThemesWarningTokensAndOnlyTheEnvironmentBadgeIsYellow(string theme, string background, string text, string border)
    {
        var page = await OpenScreenAsync(Screen.InventoryAdmin, DesktopWidth);
        await page.EvaluateAsync("theme => { localStorage.setItem('devopsapp:theme', theme); }", theme);
        await page.ReloadAsync();
        await WaitForInventoryRowsAsync(page);

        var warning = await TokenColoursAsync(page, "--colorStatusWarningBackground1", "--colorStatusWarningForeground3", "--colorStatusWarningBorder1");
        var badge = await page.GetByTestId(TestIds.InventoryNotConfigured).EvaluateAsync<string[]>(PaintScript);
        var environment = await page.GetByTestId(TestIds.LayoutEnvironment).EvaluateAsync<string[]>(PaintScript);

        CollectionAssert.AreEqual(warning, badge, "The badge must paint the theme's warning background, text and border.");
        CollectionAssert.AreEqual(new[] { background, text, border }, warning, "The theme's warning tokens must be the mockup's.");
        CollectionAssert.AreEqual(MockupEnvironmentColours, environment);
        Assert.AreNotEqual(environment[0], badge[0], "Yellow belongs to the environment badge, not to a status.");
    }

    // The mockup's environment badge in both dark themes: background, text, border.
    private static readonly string[] MockupEnvironmentColours = ["rgb(70, 49, 0)", "rgb(254, 238, 102)", "rgb(129, 116, 0)"];

    private const string PaintScript = "element => { const style = getComputedStyle(element); return [style.backgroundColor, style.color, style.borderTopColor]; }";

    // Through a probe element, so each token reads back in the rgb() form a computed style uses.
    private static Task<string[]> TokenColoursAsync(IPage page, string background, string foreground, string border) =>
        page.EvaluateAsync<string[]>(
            """
            ([background, foreground, border]) => {
                const probe = document.createElement('div');
                probe.style.cssText = `background-color: var(${background}); color: var(${foreground}); border: 1px solid var(${border});`;
                document.body.append(probe);
                const style = getComputedStyle(probe);
                const colours = [style.backgroundColor, style.color, style.borderTopColor];
                probe.remove();
                return colours;
            }
            """,
            new[] { background, foreground, border });
}
