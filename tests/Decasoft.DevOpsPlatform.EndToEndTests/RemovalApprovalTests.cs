using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class RemovalApprovalTests : BrowserTest
{
    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AnAdminApprovesARefusedRemovalAndThePageSaysWhenItEnds(int width)
    {
        var page = await OpenScreenAsync(Screen.InventoryAdmin, width);
        Inventory.WithRefusal(Refusal());
        await RefreshAsync(page);
        var refusal = page.GetByTestId(TestIds.InventoryRemovalRefusal);
        await Expect(refusal).ToContainTextAsync("would remove 6 of its 10 resources");

        await refusal.GetByTestId(TestIds.InventoryApproveRemoval).ClickAsync();

        await Expect(refusal).ToContainTextAsync("An Admin approved this removal at");
        await Expect(page.GetByTestId(TestIds.InventoryApproveRemoval)).ToHaveCountAsync(0);
        Assert.AreEqual(AuditEntry.InventoryRemovalApproved, Assert.ContainsSingle(Inventory.Audit).Action);
    }

    [TestMethod]
    public async Task AViewerIsNotShownARefusedRemoval()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        Inventory.WithRefusal(Refusal());
        await RefreshAsync(page);

        await WaitForInventoryRowsAsync(page);
        await AssertStaysAbsentAsync(page.GetByTestId(TestIds.InventoryRemovalRefusal), TimeSpan.FromSeconds(1));
        await AssertStaysAbsentAsync(page.GetByTestId(TestIds.InventoryApproveRemoval), TimeSpan.FromSeconds(1));
    }

    private static InventoryRemovalRefusal Refusal() =>
        InventoryRemovalRefusal.ForGroupScan(
            Guid.NewGuid(), Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "rg-test", 10, 6,
            InventoryRemovalRefusal.HashRows([Domain.Inventory.InventoryItem.HashResourceId("/gone")]), inventoryRunId: 1, DateTimeOffset.Parse("2026-12-05T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

    private static Task RefreshAsync(IPage page) => page.Locator("fluent-button").Filter(new() { HasText = "Refresh" }).ClickAsync();
}
