using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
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
            await Expect(page.GetByTestId(TestIds.InventoryGrid).GetByRole(AriaRole.Row).Filter(new() { HasText = resource })).ToHaveCountAsync(1);
        }

        var scanNow = page.GetByTestId(TestIds.InventoryScanNow);
        Assert.AreEqual(seesScanNow ? 1 : 0, await scanNow.CountAsync(), "Scan now comes with the scan line, drawn before the rows.");
        if (!seesScanNow)
        {
            // An absence is true at any instant, so it is watched for a while: a button drawn after the rows still fails.
            await AssertNotDrawnWithinAsync(scanNow, TimeSpan.FromSeconds(1));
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

        await page.GetByTestId(TestIds.SignOut).ClickAsync();

        await WaitForPathAsync(page, "/signed-out");
        await Expect(page.GetByTestId(TestIds.SignedOutTitle)).ToBeVisibleAsync();
        await Expect(page.GetByTestId(TestIds.LayoutUserName)).ToHaveCountAsync(0);
    }

    private static async Task AssertNotDrawnWithinAsync(ILocator locator, TimeSpan period)
    {
        try
        {
            await locator.WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = (float)period.TotalMilliseconds });
        }
        catch (TimeoutException)
        {
            return;
        }

        Assert.Fail($"{locator} was drawn within {period.TotalSeconds} s after the rows.");
    }
}
