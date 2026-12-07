using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class HiddenTypesTests : BrowserTest
{
    private const string AlertRule = "alert-cpu-high";
    private const string Detector = "failure-anomalies-app-orders";
    private const string Database = "sqldb-orders";

    // The seeded resources plus the database; the two supporting resources only once shown.
    private static readonly int VisibleCount = SeededResources.Length + 1;
    private static readonly int AllCount = SeededResources.Length + 3;

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task HiddenTypesStayOutUntilShownAndTheCountFollows(int width)
    {
        var page = await OpenWithHiddenTypesAsync(width);

        await AssertStaysAbsentAsync(InventoryItem(page, AlertRule), TimeSpan.FromSeconds(1));
        await Expect(InventoryItem(page, Database)).ToHaveCountAsync(1);
        await Expect(Summary(page)).ToHaveTextAsync($"{VisibleCount} items");

        await ShowHidden(page).ClickAsync();

        await WaitForInventoryRowsAsync(page, AllCount);
        await Expect(ShowHidden(page)).ToHaveJSPropertyAsync("checked", true);
        await Expect(InventoryItem(page, AlertRule)).ToHaveCountAsync(1);
        await Expect(InventoryItem(page, Detector)).ToHaveCountAsync(1);
        await Expect(Summary(page)).ToHaveTextAsync($"{AllCount} items");

        await ShowHidden(page).ClickAsync();

        await WaitForInventoryRowsAsync(page, VisibleCount);
        await Expect(Summary(page)).ToHaveTextAsync($"{VisibleCount} items");
    }

    [TestMethod]
    public async Task TheTypeFilterShowsFriendlyNamesUnderCategoryHeadingsAndHiddenOnesOnlyWhenShown()
    {
        var page = await OpenWithHiddenTypesAsync(DesktopWidth);

        await Expect(TypeFilterGroups(page)).ToHaveCountAsync(4);
        Assert.AreEqual(
            "Compute: App Service plan, Web or function app | Data: SQL database, SQL server | Storage: Storage account | Security: Key vault",
            await DescribeTypeFilterAsync(page));

        await ShowHidden(page).ClickAsync();

        await Expect(TypeFilterGroups(page)).ToHaveCountAsync(5);
        Assert.AreEqual(
            "Compute: App Service plan, Web or function app | Data: SQL database, SQL server | Storage: Storage account"
            + " | Monitoring: Metric alert rule, Smart detector alert rule | Security: Key vault",
            await DescribeTypeFilterAsync(page));
        Assert.AreEqual("microsoft.insights/metricalerts", await page.GetByTestId(TestIds.InventoryTypeFilter).Locator("option", new() { HasText = "Metric alert rule" }).GetAttributeAsync("value"));
    }

    [TestMethod]
    public async Task HidingTypesAgainDropsAHiddenTypeTheFilterWasSetTo()
    {
        var page = await OpenWithHiddenTypesAsync(DesktopWidth);
        await ShowHidden(page).ClickAsync();
        await WaitForInventoryRowsAsync(page, AllCount);
        await page.GetByTestId(TestIds.InventoryTypeFilter).SelectOptionAsync(new SelectOptionValue { Label = "Metric alert rule" });
        await page.GetByTestId(TestIds.InventoryFilters).Locator("fluent-button").Filter(new() { HasText = "Apply" }).ClickAsync();
        await WaitForInventoryRowsAsync(page, 1);

        await ShowHidden(page).ClickAsync();

        await WaitForInventoryRowsAsync(page, VisibleCount);
        await Expect(page.GetByTestId(TestIds.InventoryTypeFilter)).ToHaveValueAsync(string.Empty);
    }

    [TestMethod]
    public async Task TheChoiceLastsWhileTheCircuitDoes()
    {
        var page = await OpenWithHiddenTypesAsync(DesktopWidth);
        await ShowHidden(page).ClickAsync();
        await WaitForInventoryRowsAsync(page, AllCount);

        await NavLink(page, "Projects").ClickAsync();
        await Expect(page.GetByTestId(TestIds.ProjectCard).First).ToBeVisibleAsync();
        await NavLink(page, "Inventory").ClickAsync();

        await WaitForInventoryRowsAsync(page, AllCount);
        await Expect(ShowHidden(page)).ToHaveJSPropertyAsync("checked", true);

        await page.ReloadAsync();

        await WaitForInventoryRowsAsync(page, VisibleCount);
        await Expect(ShowHidden(page)).ToHaveJSPropertyAsync("checked", false);
    }

    private async Task<IPage> OpenWithHiddenTypesAsync(int width)
    {
        var page = await OpenAsync(width);
        Inventory
            .WithResource(AlertRule, "microsoft.insights/metricalerts")
            .WithResource(Detector, "Microsoft.AlertsManagement/smartDetectorAlertRules")
            .WithResource(Database, "Microsoft.Sql/servers/databases");
        await SignInAsync(page, "admin");
        await WaitForInventoryRowsAsync(page, VisibleCount);
        return page;
    }

    // The web component keeps its checked state in its own property; the accessibility tree Playwright reads lacks its role.
    private static ILocator ShowHidden(IPage page) => page.GetByTestId(TestIds.InventoryShowHidden);

    private static ILocator Summary(IPage page) => page.Locator(".pager .summary");

    private static ILocator TypeFilterGroups(IPage page) => page.GetByTestId(TestIds.InventoryTypeFilter).Locator("optgroup");

    private static Task<string> DescribeTypeFilterAsync(IPage page) =>
        TypeFilterGroups(page).EvaluateAllAsync<string>(
            "groups => groups.map(g => g.label + ': ' + [...g.querySelectorAll('option')].map(o => o.textContent.trim()).join(', ')).join(' | ')");
}
