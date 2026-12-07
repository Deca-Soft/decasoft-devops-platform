using System.Globalization;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.WebTests;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class LocalTimeTests : BrowserTest
{
    // UTC-3 all year, so the seeded 10:00 UTC is 07:00 there.
    private const string BuenosAires = "America/UTC/Buenos_Aires";
    private static readonly DateTimeOffset SeenAt = DateTimeOffset.Parse("2026-12-05T10:00:00Z", CultureInfo.InvariantCulture);

    private static readonly Dictionary<string, string> ConfiguredGroup = new()
    {
        ["Inventory:ResourceGroups:0:SubscriptionId"] = InMemoryInventory.Subscription.ToString("D"),
        ["Inventory:ResourceGroups:0:ResourceGroup"] = InMemoryInventory.DefaultGroup,
    };

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task TheInventoryShowsTimesInTheBrowsersZoneWithTheExactUtcTimeInTheirTooltip(int width)
    {
        var page = await OpenAsync(width, timeZoneId: BuenosAires, settings: ConfiguredGroup);
        Inventory.WithRun(FinishedRun()).WithScan(CompletedScan(inventoryRunId: 1));

        await SignInAsync(page, "viewer");
        await WaitForInventoryRowsAsync(page);

        var lastSeen = InventoryItem(page, "app-orders").Locator("time");
        await Expect(lastSeen).ToHaveTextAsync("Dec 5, 07:00");
        await Expect(lastSeen).ToHaveAttributeAsync("title", "2026-12-05 10:00:00 UTC");
        var scanLine = page.GetByTestId(TestIds.InventoryScanLine);
        await Expect(scanLine).ToHaveTextAsync("Read from Azure Resource Graph · last scan Dec 5, 07:00");
        await Expect(scanLine.Locator("time")).ToHaveAttributeAsync("title", "2026-12-05 10:00:00 UTC");
    }

    private static InventoryRun FinishedRun()
    {
        var run = InventoryRun.Start(Guid.NewGuid(), SeenAt);
        run.Finish(run.Version, SeenAt.AddMinutes(5));
        return run;
    }

    private static InventoryScan CompletedScan(int inventoryRunId)
    {
        var scan = InventoryScan.Start(InMemoryInventory.Subscription, InMemoryInventory.DefaultGroup, SeenAt, inventoryRunId);
        scan.Complete(1, 0, SeenAt);
        return scan;
    }
}
