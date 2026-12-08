using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// The Home page (DOP-147): its screens, seeded as the request screens are.
public abstract partial class BrowserTest
{
    internal static ILocator DecideItems(IPage page) => page.GetByTestId(TestIds.HomeDecideList).GetByTestId(TestIds.RequestListItem);

    internal static ILocator MineItems(IPage page) => page.GetByTestId(TestIds.HomeMineList).GetByTestId(TestIds.RequestListItem);

    internal static ILocator RunItems(IPage page) => page.GetByTestId(TestIds.HomeRunList).GetByTestId(TestIds.RequestListItem);

    private async Task OpenHomeScreenAsync(IPage page, Screen screen)
    {
        switch (screen)
        {
            case Screen.HomeApprover:
                var (dev, production) = await SeedRequestsAsync();
                await SeedNotificationsAsync(dev, production);
                await SignInAsync(page, "approver");
                await GoToAsync(page, "/");
                await Expect(DecideItems(page)).ToHaveCountAsync(2);
                await Expect(page.GetByTestId(TestIds.HomeActivityItem)).ToHaveCountAsync(2);
                await Expect(page.GetByTestId(TestIds.NotificationCount)).ToHaveTextAsync("1");
                break;
            case Screen.HomeRequester:
                var (approved, _) = await SeedRequestsAsync();
                await ApproveSeededAsync(approved);
                var devEnvironment = Inventory.Projects.Environments.Single(e => e.ResourceGroup == DevResourceGroup);
                var requester = await UserIdOfAsync(RequesterObjectId);
                Seeds.Previewed(Platform, devEnvironment, requester, "stplatformdraft03", RequestsSeededAt.AddMinutes(40));
                Seeds.PreviewFailed(Platform, devEnvironment, requester, "stplatformdraft04", RequestsSeededAt.AddMinutes(50));
                await SignInAsync(page, "requester");
                await GoToAsync(page, "/");
                await Expect(MineItems(page)).ToHaveCountAsync(2);
                await Expect(RunItems(page)).ToHaveCountAsync(1);
                await Expect(page.GetByTestId(TestIds.HomeActivityEmpty)).ToBeVisibleAsync();
                break;
            case Screen.HomeViewer:
                await SignInAsync(page, "viewer");
                await GoToAsync(page, "/");
                await Expect(page.GetByTestId(TestIds.HomeHowItWorks)).ToBeVisibleAsync();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(screen), screen, null);
        }

        await WaitForLocalTimesAsync(page);
    }
}
