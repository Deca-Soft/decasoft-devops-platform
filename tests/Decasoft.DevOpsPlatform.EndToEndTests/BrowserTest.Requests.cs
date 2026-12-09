using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;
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

    private const string VerifiedAccountId = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-platform-dev/providers/Microsoft.Storage/storageAccounts/stplatformdev01";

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
        return await scope.ServiceProvider.GetRequiredService<UserRegistration>().RegisterAsync(objectId, [], TestContext.CancellationToken);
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

    /// <summary>
    /// The Approver's approval items for both seeded requests, made 5 minutes and 2 days before the host's clock so their
    /// relative times read the same on every run; the older one read.
    /// </summary>
    internal async Task SeedNotificationsAsync(ChangeRequest dev, ChangeRequest production)
    {
        var approver = await UserIdOfAsync(ApproverObjectId);
        var now = Clock.GetUtcNow();
        var notifications = Host.Requests.Notifications;
        notifications.Add(Notification.Create(approver, NotificationType.ApprovalNeeded, production.Id, NotificationSource.AuditEntry, sourceId: 900, now.AddDays(-2)));
        notifications.Add(Notification.Create(approver, NotificationType.ApprovalNeeded, dev.Id, NotificationSource.AuditEntry, sourceId: 901, now.AddMinutes(-5)));
        await notifications.MarkReadAsync(notifications.Rows[0].Id, approver, now, TestContext.CancellationToken);
    }

    /// <summary>The Approver's approval of a seeded dev request, ten minutes after the seeds: it waits to be marked as run.</summary>
    internal async Task ApproveSeededAsync(ChangeRequest request) =>
        Seeds.Approve(request, Inventory.Projects.Environments.Single(e => e.ResourceGroup == DevResourceGroup), await UserIdOfAsync(ApproverObjectId), RequestsSeededAt.AddMinutes(10));

    /// <summary>Approved, marked as run by the requester, and failed by a check that found the account's TLS setting changed.</summary>
    internal async Task FailedSeededAsync(ChangeRequest request)
    {
        await ApproveSeededAsync(request);
        Seeds.RunAndVerify(
            request, await UserIdOfAsync(RequesterObjectId), RequestsSeededAt.AddMinutes(20),
            new ComparedChange(VerifiedAccountId, PreviewChangeKind.Modify, [new("properties.minimumTlsVersion", PropertyChangeKind.Modify)]));
    }

    internal static ILocator ReadyToRunItems(IPage page) => page.GetByTestId(TestIds.ApprovalsRunList).GetByTestId(TestIds.RequestListItem);

    internal static async Task OpenNotificationsAsync(IPage page)
    {
        await page.GetByTestId(TestIds.NotificationBell).ClickAsync();
        await Expect(page.GetByTestId(TestIds.NotificationPanel)).ToBeVisibleAsync();
    }

    internal Task GoToAsync(IPage page, string path) => page.GotoAsync(new Uri(Host.Root, path.TrimStart('/')).AbsoluteUri);

    /// <summary>
    /// The page's preview has finished. The host's clock stands still, so the page's own 30-second check never runs: only the
    /// preview job's event can bring the result in.
    /// </summary>
    internal static Task WaitForPreviewAsync(IPage page) =>
        Expect(page.GetByTestId(TestIds.RequestChanges).Or(page.GetByTestId(TestIds.RequestPreviewFailed)).First).ToBeVisibleAsync();

    internal static ILocator RequestDialog(IPage page) =>
        page.Locator("fluent-dialog").Filter(new() { Has = page.GetByTestId(TestIds.RequestDialog) });

    internal static async Task ConfirmRequestDialogAsync(IPage page, string button)
    {
        var dialog = RequestDialog(page);
        await Expect(dialog.GetByTestId(TestIds.RequestDialog)).ToBeVisibleAsync();
        await dialog.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex($@"^\s*{Regex.Escape(button)}\s*$") }).ClickAsync();
    }

    /// <summary>
    /// Approve as the page offers it (DOP-43): the dialog, the provider's fresh sign-in as <paramref name="user"/>, and the dialog
    /// again, which the page opens on its return.
    /// </summary>
    internal async Task ApproveThroughStepUpAsync(IPage page, string user, string button = "Approve v1")
    {
        await page.GetByTestId(TestIds.RequestApprove).ClickAsync();
        await ConfirmRequestDialogAsync(page, button);
        await Provider.VerifyAsync(page, Host.Root, user);
        await ConfirmRequestDialogAsync(page, button);
    }

    internal static Task ExpectStatusAsync(IPage page, string status) =>
        Expect(page.GetByTestId(TestIds.RequestStatus)).ToHaveTextAsync(status);

    // Times first show in UTC and again once the page reads the browser's zone.
    internal static Task WaitForLocalTimesAsync(IPage page) =>
        Expect(page.Locator("time").Filter(new() { HasTextRegex = UtcFallback() })).ToHaveCountAsync(0);

    private async Task OpenRequestScreenAsync(IPage page, Screen screen)
    {
        var (dev, production) = await SeedRequestsAsync();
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
                await page.GetByTestId(TestIds.NewRequestBlueprint).SelectOptionAsync(new SelectOptionValue { Label = "Private storage account" });
                await Expect(page.GetByTestId(TestIds.NewRequestProposal)).ToContainTextAsync(DevResourceGroup);
                await page.Mouse.MoveAsync(0, 0);
                break;
            case Screen.RequestRequester:
                await SignInAsync(page, "requester");
                await GoToAsync(page, "/requests/1");
                await Expect(page.GetByTestId(TestIds.RequestChanges)).ToBeVisibleAsync();
                break;
            case Screen.RequestApproved:
                await ApproveSeededAsync(dev);
                await SignInAsync(page, "requester");
                await GoToAsync(page, $"/requests/{dev.Id}");
                await Expect(page.GetByTestId(TestIds.RequestMarkRun)).ToBeVisibleAsync();
                await Expect(page.GetByTestId(TestIds.RequestChanges)).ToBeVisibleAsync();
                // The panel sits below the scripts, out of the first view at either width; the shell scrolls inside its content area.
                await page.GetByTestId(TestIds.RequestRun).EvaluateAsync("e => e.scrollIntoView({ block: 'center' })");
                break;
            case Screen.RequestVerified:
                await ApproveSeededAsync(dev);
                Seeds.RunAndVerify(dev, await UserIdOfAsync(RequesterObjectId), RequestsSeededAt.AddMinutes(20), new ComparedChange(VerifiedAccountId, PreviewChangeKind.NoChange, []));
                await SignInAsync(page, "requester");
                await GoToAsync(page, $"/requests/{dev.Id}");
                await Expect(page.GetByTestId(TestIds.RequestVerification)).ToHaveAttributeAsync("data-status", "Verified");
                await page.GetByTestId(TestIds.RequestRun).EvaluateAsync("e => e.scrollIntoView({ block: 'center' })");
                break;
            case Screen.RequestFailed:
                await FailedSeededAsync(dev);
                await SignInAsync(page, "requester");
                await GoToAsync(page, $"/requests/{dev.Id}");
                await Expect(page.GetByTestId(TestIds.RequestRetry)).ToBeVisibleAsync();
                await page.GetByTestId(TestIds.RequestRun).EvaluateAsync("e => e.scrollIntoView({ block: 'center' })");
                break;
            case Screen.RequestPreviewFailed:
                var failedDraft = Seeds.PreviewFailed(
                    Platform, Inventory.Projects.Environments.Single(e => e.ResourceGroup == DevResourceGroup), await UserIdOfAsync(RequesterObjectId), "stplatformdraft04", RequestsSeededAt.AddMinutes(50));
                await SignInAsync(page, "requester");
                await GoToAsync(page, $"/requests/{failedDraft.Id}");
                await Expect(page.GetByTestId(TestIds.RequestSubmitHint)).ToBeVisibleAsync();
                break;
            case Screen.Approvals:
                await SignInAsync(page, "approver");
                await GoToAsync(page, "/approvals");
                await Expect(page.GetByTestId(TestIds.RequestListItem)).ToHaveCountAsync(2);
                await Expect(page.GetByTestId(TestIds.RequestChanges)).ToBeVisibleAsync();
                break;
            case Screen.ApprovalsReadyToRun:
                await ApproveSeededAsync(dev);
                await SignInAsync(page, "approver");
                await GoToAsync(page, "/approvals");
                await Expect(ReadyToRunItems(page)).ToHaveCountAsync(1);
                await Expect(page.GetByTestId(TestIds.ApprovalsList).GetByTestId(TestIds.RequestListItem)).ToHaveCountAsync(1);
                await Expect(page.GetByTestId(TestIds.RequestChanges)).ToBeVisibleAsync();
                break;
            case Screen.Notifications:
                await SeedNotificationsAsync(dev, production);
                await SignInAsync(page, "approver");
                await GoToAsync(page, "/approvals");
                await Expect(page.GetByTestId(TestIds.RequestChanges)).ToBeVisibleAsync();
                await Expect(page.GetByTestId(TestIds.NotificationCount)).ToHaveTextAsync("1");
                await OpenNotificationsAsync(page);
                await Expect(page.GetByTestId(TestIds.NotificationItem)).ToHaveCountAsync(2);
                // The pointer is left on the bell; its hover background would enter the image.
                await page.Mouse.MoveAsync(0, 0);
                break;
            case Screen.Execution:
                await FailedSeededAsync(dev);
                await SeedExecutionGroupsAsync();
                await SignInAsync(page, "approver");
                await GoToAsync(page, $"/execution?request={dev.Id}");
                await Expect(ExecutionItems(page, TestIds.ExecutionFailed)).ToHaveCountAsync(1);
                await Expect(page.GetByTestId(TestIds.RequestRunHistory)).ToBeVisibleAsync();
                await Expect(page.GetByTestId(TestIds.RequestChanges)).ToBeVisibleAsync();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(screen), screen, null);
        }

        await WaitForLocalTimesAsync(page);
    }

    /// <summary>Two more of the Requester's dev requests, approved by the Approver: one ready to run, and one run and verified.</summary>
    internal async Task<(ChangeRequest Ready, ChangeRequest Verified)> SeedExecutionGroupsAsync()
    {
        var environment = Inventory.Projects.Environments.Single(e => e.ResourceGroup == DevResourceGroup);
        var requester = await UserIdOfAsync(RequesterObjectId);
        var approver = await UserIdOfAsync(ApproverObjectId);
        var ready = Seeds.Submitted(Platform, environment, requester, "stplatformready03", RequestsSeededAt.AddMinutes(30));
        Seeds.Approve(ready, environment, approver, RequestsSeededAt.AddMinutes(35));
        var verified = Seeds.Submitted(Platform, environment, requester, "stplatformdone04", RequestsSeededAt.AddMinutes(40));
        Seeds.Approve(verified, environment, approver, RequestsSeededAt.AddMinutes(45));
        Seeds.RunAndVerify(verified, requester, RequestsSeededAt.AddMinutes(50), new ComparedChange(VerifiedAccountId, PreviewChangeKind.NoChange, []));
        return (ready, verified);
    }

    internal static ILocator ExecutionItems(IPage page, string group) => page.GetByTestId(group).GetByTestId(TestIds.RequestListItem);
}
