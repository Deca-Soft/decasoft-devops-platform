using Decasoft.DevOpsPlatform.Web.UI;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class SignOutTests : BrowserTest
{
    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task SigningOutEndsTheSessionHereAndInTheUsersOtherTab(int width)
    {
        var page = await OpenAsync(width);
        await SignInAsync(page, "viewer");
        await WaitForInventoryRowsAsync(page);
        var otherTab = await NewTabAsync();
        await otherTab.GotoAsync(new Uri(Host.Root, "inventory").AbsoluteUri);
        await WaitForInventoryRowsAsync(otherTab);

        await OpenProfileMenuAsync(page);
        await page.GetByTestId(TestIds.SignOut).ClickAsync();
        await WaitForPathAsync(page, "/signed-out");

        // The other tab's circuit outlives the cookie; only the server-side end of the session takes its data away.
        await Expect(otherTab.GetByTestId(TestIds.AccessMessage)).ToContainTextAsync(DomainErrorTranslator.SessionEnded.Text, new() { Timeout = 15_000 });
        await Expect(otherTab.GetByTestId(TestIds.InventoryGrid)).ToHaveCountAsync(0);
        await Expect(otherTab.GetByTestId(TestIds.InventoryCards)).ToHaveCountAsync(0);
        await AssertStaysAbsentAsync(otherTab.GetByTestId(TestIds.LayoutUserName), TimeSpan.FromSeconds(1));

        await page.GotoAsync(new Uri(Host.Root, "inventory").AbsoluteUri);
        await page.WaitForURLAsync(url => url.StartsWith(Provider.AuthorizeEndpoint + "?", StringComparison.Ordinal));
    }
}
