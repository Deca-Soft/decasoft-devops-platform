using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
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
    [DataRow("Name", InventoryItemSort.Name, true)]
    [DataRow("Resource group", InventoryItemSort.ResourceGroup, false)]
    [DataRow("Last seen", InventoryItemSort.LastSeen, false)]
    public async Task ASortableHeaderAsksTheServerForItsSort(string header, InventoryItemSort sort, bool descending)
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        var grid = page.GetByTestId(TestIds.InventoryGrid);

        // Name is already sorted ascending, so its first click turns the order round.
        await grid.GetByRole(AriaRole.Button, new() { Name = header, Exact = true }).ClickAsync();

        var request = await NextPageRequestAsync(r => r.Page.Sort == sort && r.Page.Descending == descending);
        Assert.AreEqual(0, request.Page.StartIndex);
    }

    [TestMethod]
    [DataRow("Type")]
    [DataRow("Location")]
    public async Task AHeaderTheServerCannotSortByIsNotAButton(string header)
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        var grid = page.GetByTestId(TestIds.InventoryGrid);

        await Expect(grid.GetByRole(AriaRole.Columnheader, new() { Name = header, Exact = true })).ToHaveCountAsync(1);
        await Expect(grid.GetByRole(AriaRole.Button, new() { Name = header, Exact = true })).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task TheTypeFilterShowsFriendlyNamesAndSendsTheRawType()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        var filter = page.GetByTestId(TestIds.InventoryTypeFilter);
        await Expect(filter.Locator("option:checked")).ToHaveTextAsync("All types");

        await filter.SelectOptionAsync(new SelectOptionValue { Label = "Key vault" });
        await ApplyFilterAsync(page);

        await NextPageRequestAsync(r => r.Filter.Type == "Microsoft.KeyVault/vaults");
    }

    [TestMethod]
    public async Task TheTypeFilterOffersTheInventorysOwnTypesUnknownOnesByTheirRawName()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        var filter = page.GetByTestId(TestIds.InventoryTypeFilter);

        // The seeded types only: no Event Grid topic is in the inventory, and SQL servers have no friendly name.
        await Expect(filter.Locator("option")).ToHaveTextAsync(
            ["All types", "App Service plan", "Key vault", "Microsoft.Sql/servers", "Storage account", "Web or function app"]);

        await filter.SelectOptionAsync(new SelectOptionValue { Label = "Microsoft.Sql/servers" });
        await ApplyFilterAsync(page);

        await NextPageRequestAsync(r => r.Filter.Type == "Microsoft.Sql/servers");
    }

    [TestMethod]
    public async Task AllTypesSendsNoTypeFilter()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        var seen = Inventory.PageRequests.Count;

        await ApplyFilterAsync(page);

        var request = await NextPageRequestAsync(_ => true, after: seen);
        Assert.IsNull(request.Filter.Type);
    }

    [TestMethod]
    public async Task AVeryLongNameEndsInAnEllipsisInTheGridAndKeepsItsFullNameInItsTitle()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        var name = InventoryItem(page, LongResourceName).Locator($"[title='{LongResourceName}']");

        var widths = await name.EvaluateAsync<int[]>("e => [e.scrollWidth, e.clientWidth]");

        Assert.IsGreaterThan(widths[1], widths[0], "The long name is shown whole: the column grows instead of truncating it.");
        Assert.AreEqual("ellipsis", await name.EvaluateAsync<string>("e => getComputedStyle(e).textOverflow"));
        var problems = await ScreenChecks.LayoutProblemsAsync(page, [TestIds.InventoryGrid]);
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public async Task AVeryLongNameShowsInFullOnThePhoneCard()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, PhoneWidth);
        var name = InventoryItem(page, LongResourceName).Locator($"[title='{LongResourceName}']");

        await Expect(name).ToHaveTextAsync(LongResourceName);
        var widths = await name.EvaluateAsync<int[]>("e => [e.scrollWidth, e.clientWidth]");

        Assert.IsLessThanOrEqualTo(widths[1], widths[0], "The card cuts the long name off instead of wrapping it.");
        var problems = await ScreenChecks.LayoutProblemsAsync(page, [TestIds.InventoryCards]);
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    private static Task ApplyFilterAsync(IPage page) =>
        page.GetByTestId(TestIds.InventoryFilters).Locator("fluent-button").Filter(new() { HasText = "Apply" }).ClickAsync();

    // The grid asks the server from the circuit after the click returns, so the request is waited for.
    private async Task<(InventoryItemFilter Filter, PageRequest<InventoryItemSort> Page)> NextPageRequestAsync(
        Func<(InventoryItemFilter Filter, PageRequest<InventoryItemSort> Page), bool> match, int after = 0)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var found = Inventory.PageRequests.Skip(after).LastOrDefault(match);
            if (found.Page is not null)
            {
                return found;
            }

            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"The server got no matching page request; it got: {string.Join("; ", Inventory.PageRequests.Select(r => $"{r.Page.Sort} desc={r.Page.Descending} type={r.Filter.Type ?? "(none)"}"))}.");
            }

            await Task.Delay(100);
        }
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
        var page = await OpenScreenAsync(Screen.InventoryNotConfigured, DesktopWidth);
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
    public async Task TheWarningBadgeTakesTheMockupsWarningTokensAndTheEnvironmentBadgeKeepsItsYellow(string theme, string background, string text, string border)
    {
        var page = await OpenScreenAsync(Screen.InventoryNotConfigured, DesktopWidth);
        await page.EvaluateAsync("theme => { localStorage.setItem('devopsapp:theme', theme); }", theme);
        await page.ReloadAsync();
        await WaitForInventoryRowsAsync(page);

        var warning = await TokenColoursAsync(page, "--colorStatusWarningBackground1", "--colorStatusWarningForeground3", "--colorStatusWarningBorder1");
        var badge = await page.GetByTestId(TestIds.InventoryNotConfigured).EvaluateAsync<string[]>(PaintScript);
        var environment = await page.GetByTestId(TestIds.LayoutEnvironment).EvaluateAsync<string[]>(PaintScript);

        CollectionAssert.AreEqual(warning, badge, "The badge must paint the theme's warning background, text and border.");
        CollectionAssert.AreEqual(new[] { background, text, border }, warning, "The theme's warning tokens must be the mockup's.");
        CollectionAssert.AreEqual(MockupEnvironmentColours, environment);
        Assert.AreNotEqual(environment[0], badge[0], "The warning badge must not share the environment badge's yellow.");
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
