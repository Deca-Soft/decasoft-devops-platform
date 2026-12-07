using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// The request pages (DOP-101): their seeds, screens and the steps the request tests share.
public abstract partial class BrowserTest
{
    internal const string DevResourceGroup = "rg-platform-dev";
    internal const string DevEnvironment = "dev";

    // Fixed, so the screens that show the requests' times look the same on every run.
    internal static readonly DateTimeOffset RequestsSeededAt = new(2026, 12, 7, 9, 30, 0, TimeSpan.Zero);

    internal static readonly Guid ApproverObjectId = Guid.Parse("10000000-0000-0000-0000-000000000002");

    internal Project Platform => Inventory.Projects.Projects.Single(p => p.Key == "platform");

    internal ProjectEnvironment Production => Inventory.Projects.Environments.Single(e => e.ResourceGroup == InMemoryInventory.DefaultGroup);

    internal RequestSeeds Seeds => new(Host.Requests, Inventory);

    /// <summary>A non-production environment of the platform project, which the Requester is a member of.</summary>
    internal ProjectEnvironment AddDevEnvironment() =>
        Inventory.Projects.AddEnvironment(Platform, DevEnvironment, InMemoryInventory.Subscription, DevResourceGroup, EnvironmentKind.Dev, isProduction: false);

    /// <summary>The platform user a provider account becomes at sign-in, made now so a seed can name it.</summary>
    internal async Task<int> UserIdOfAsync(Guid objectId)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<UserRegistration>().RegisterAsync(objectId, TestContext.CancellationToken);
    }

    /// <summary>The Requester's submitted request in dev (CR-1) and, twenty minutes later, one in production (CR-2).</summary>
    internal async Task<(ChangeRequest Dev, ChangeRequest Production)> SeedRequestsAsync()
    {
        var dev = AddDevEnvironment();
        var requester = await UserIdOfAsync(RequesterObjectId);
        return (
            Seeds.Submitted(Platform, dev, requester, "stplatformlogs01", RequestsSeededAt),
            Seeds.Submitted(Platform, Production, requester, "stplatformdata02", RequestsSeededAt.AddMinutes(20)));
    }

    internal Task GoToAsync(IPage page, string path) => page.GotoAsync(new Uri(Host.Root, path.TrimStart('/')).AbsoluteUri);

    /// <summary>The page's preview has finished: the page checks every 5 seconds of the host's clock, which stands still unless moved.</summary>
    internal async Task WaitForPreviewAsync(IPage page)
    {
        var finished = page.GetByTestId(TestIds.RequestChanges).Or(page.GetByTestId(TestIds.RequestPreviewFailed));
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (await finished.CountAsync() > 0)
            {
                return;
            }

            Clock.Advance(TimeSpan.FromSeconds(5));
            try
            {
                await finished.First.WaitForAsync(new() { Timeout = 1_000 });
                return;
            }
            catch (TimeoutException)
            {
            }
        }

        await Expect(finished.First).ToBeVisibleAsync();
    }

    internal static ILocator RequestDialog(IPage page) =>
        page.Locator("fluent-dialog").Filter(new() { Has = page.GetByTestId(TestIds.RequestDialog) });

    internal static async Task ConfirmRequestDialogAsync(IPage page, string button)
    {
        var dialog = RequestDialog(page);
        await Expect(dialog.GetByTestId(TestIds.RequestDialog)).ToBeVisibleAsync();
        await dialog.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex($@"^\s*{Regex.Escape(button)}\s*$") }).ClickAsync();
    }

    internal static Task ExpectStatusAsync(IPage page, string status) =>
        Expect(page.GetByTestId(TestIds.RequestStatus)).ToHaveTextAsync(status);

    // Times first show in UTC and again once the page reads the browser's zone.
    internal static Task WaitForLocalTimesAsync(IPage page) =>
        Expect(page.Locator("time").Filter(new() { HasTextRegex = UtcFallback() })).ToHaveCountAsync(0);

    private async Task OpenRequestScreenAsync(IPage page, Screen screen)
    {
        await SeedRequestsAsync();
        switch (screen)
        {
            case Screen.MyRequests:
                await SignInAsync(page, "requester");
                await GoToAsync(page, "/requests");
                await Expect(page.GetByTestId(TestIds.RequestListItem)).ToHaveCountAsync(2);
                break;
            case Screen.NewRequest:
                await SignInAsync(page, "requester");
                await GoToAsync(page, "/requests/new");
                await page.GetByTestId(TestIds.NewRequestProject).SelectOptionAsync(new SelectOptionValue { Label = "platform" });
                await page.GetByTestId(TestIds.NewRequestEnvironment).SelectOptionAsync(new SelectOptionValue { Label = "dev · Development" });
                await Expect(page.GetByTestId(TestIds.NewRequestProposal)).ToContainTextAsync(DevResourceGroup);
                await page.Mouse.MoveAsync(0, 0);
                break;
            case Screen.RequestRequester:
                await SignInAsync(page, "requester");
                await GoToAsync(page, "/requests/1");
                await Expect(page.GetByTestId(TestIds.RequestChanges)).ToBeVisibleAsync();
                break;
            case Screen.Approvals:
                await SignInAsync(page, "approver");
                await GoToAsync(page, "/approvals");
                await Expect(page.GetByTestId(TestIds.RequestListItem)).ToHaveCountAsync(2);
                await Expect(page.GetByTestId(TestIds.RequestChanges)).ToBeVisibleAsync();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(screen), screen, null);
        }

        await WaitForLocalTimesAsync(page);
    }
}
