using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class SignInTests : BrowserTest
{
    [TestMethod]
    [DataRow("admin", "Local Admin", true, DesktopWidth)]
    [DataRow("admin", "Local Admin", true, PhoneWidth)]
    [DataRow("viewer", "Local Viewer", false, DesktopWidth)]
    [DataRow("viewer", "Local Viewer", false, PhoneWidth)]
    public async Task AUserWithAnAppRolePicksThemselvesAtTheProviderAndSeesTheSeededInventory(string user, string name, bool seesScanNow, int width)
    {
        var page = await OpenAsync(width);

        await SignInAsync(page, user);

        await WaitForInventoryRowsAsync(page);
        Assert.AreEqual(new Uri(Host.Root, "inventory").AbsoluteUri, page.Url);
        await Expect(page.GetByTestId(TestIds.LayoutUserName)).ToHaveTextAsync(name);
        foreach (var resource in SeededResources)
        {
            await Expect(InventoryItem(page, resource)).ToHaveCountAsync(1);
        }

        var scanNow = page.GetByTestId(TestIds.InventoryScanNow);
        if (seesScanNow)
        {
            await Expect(scanNow).ToHaveCountAsync(1);
        }
        else
        {
            await AssertStaysAbsentAsync(scanNow, TimeSpan.FromSeconds(1));
        }
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AUserWithoutAnAppRoleReachesAccessDeniedSeesTheirNameAndCanSignOut(int width)
    {
        var page = await OpenAsync(width);

        await SignInAsync(page, "roleless");

        await WaitForPathAsync(page, "/access-denied");
        await Expect(page.GetByTestId(TestIds.AccessDeniedTitle)).ToBeVisibleAsync();
        await Expect(page.GetByTestId(TestIds.LayoutUserName)).ToHaveTextAsync("Local Roleless");
        await Expect(page.GetByTestId(TestIds.InventoryGrid)).ToHaveCountAsync(0);
        await Expect(page.GetByTestId(TestIds.InventoryCards)).ToHaveCountAsync(0);

        await page.GetByTestId(TestIds.SignOut).ClickAsync();

        await WaitForPathAsync(page, "/signed-out");
        await Expect(page.GetByTestId(TestIds.SignedOutTitle)).ToBeVisibleAsync();
        await AssertStaysAbsentAsync(page.GetByTestId(TestIds.LayoutUserName), TimeSpan.FromSeconds(1));
    }
}
