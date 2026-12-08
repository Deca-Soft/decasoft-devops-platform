using System.Globalization;
using System.Net;
using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Hosts.Web.Components;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// The inventory page rendered in a circuit scope of the real host, for a user signed in through the real callback.
[TestClass]
public sealed class InventoryPageTests
{
    private const string Resource = "app-visible-only-with-access";
    private const string LoadError = "The inventory couldn't be loaded. Try again in a moment.";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AViewerSeesTheInventoryRows()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(Resource, html);
    }

    // No circuit, so the browser's zone is never read: the state every page starts in.
    [TestMethod]
    public async Task UntilTheBrowsersZoneIsKnownLastSeenShowsInUtcWithItsExactUtcTimeAsATooltip()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        const string lastSeen = "<time datetime=\"2026-12-05T10:00:00Z\" title=\"2026-12-05 10:00:00 UTC\">Dec 5, 10:00 UTC</time>";
        Assert.AreEqual(2, html.Split(lastSeen).Length - 1, "Once in the grid and once on the phone card.");
    }

    [TestMethod]
    public async Task ARowsReadThatFailsShowsTheLoadError()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        var inventory = Member().WithResource(Resource);
        inventory.ListFailure = new TimeoutException("The database did not answer.");
        await using var factory = CreateFactory(entra, inventory: inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains($"data-testid=\"{TestIds.InventoryError}\"", html);
        Assert.Contains(LoadError, html);
        Assert.DoesNotContain(Resource, html);
    }

    [TestMethod]
    public async Task ARefreshThatLoadsTheRowsClearsTheLoadError()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        var inventory = Member().WithResource(Resource);
        inventory.ListFailure = new TimeoutException("The database did not answer.");
        await using var factory = CreateFactory(entra, inventory: inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        Assert.Contains(LoadError, WebUtility.HtmlDecode(await page.HtmlAsync()), "Arranged: the first load failed.");
        inventory.ListFailure = null;

        await page.InvokeAsync(() => PressRefreshAsync(inventoryPage));
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.DoesNotContain(LoadError, html);
        Assert.Contains(Resource, html);
    }

    [TestMethod]
    [DataRow("Viewer", false)]
    [DataRow("Requester", false)]
    [DataRow("Approver", false)]
    [DataRow("BackupApprover", false)]
    [DataRow("Admin", true)]
    public async Task TheScanButtonIsShownOnlyToAnAdmin(string role, bool shown)
    {
        using var entra = new LocalEntra { Roles = [role] };
        await using var factory = CreateFactory(entra);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = await page.HtmlAsync();

        Assert.AreEqual(shown, html.Contains($"data-testid=\"{TestIds.InventoryScanNow}\"", StringComparison.Ordinal));
        Assert.Contains(Resource, WebUtility.HtmlDecode(html));
    }

    [TestMethod]
    public async Task ACircuitWithoutAnAppRoleSeesThePermissionMessageAndNoRows()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken, withoutRoles: true);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("You don't have permission to do this.", html);
        Assert.DoesNotContain("Sign in again</a>", html);
        Assert.DoesNotContain(Resource, html);
    }

    [TestMethod]
    public async Task ACircuitWhoseUserSignedOutElsewhereSeesTheSignInMessageAndNoRows()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken), TestContext.CancellationToken);
        await EntraSignIn.SignOutAsync(client, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("Your session ended. Sign in again.", html);
        Assert.Contains("<a href=\"https://localhost/inventory\" target=\"_top\">Sign in again</a>", html);
        Assert.DoesNotContain(Resource, html);
    }

    [TestMethod]
    public async Task ASignOutInAnotherBrowserReplacesTheRowsWithTheSessionEndedMessage()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, settings: new Dictionary<string, string> { ["Session:RevalidationInterval"] = "01:00:00" });
        using var signsOut = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(signsOut, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        await using var page = await RenderedPage.RenderAsync<Routes>(circuit, "/inventory");
        Assert.Contains(Resource, WebUtility.HtmlDecode(await page.HtmlAsync()), "The rows must be on screen before the sign-out.");

        await EntraSignIn.SignOutAsync(signsOut, TestContext.CancellationToken);
        await page.SettleAsync();
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(DomainErrorTranslator.SessionEnded.Text, html);
        Assert.DoesNotContain(DomainErrorTranslator.AccountChanged.Text, html);
        Assert.DoesNotContain(Resource, html);
    }

    // The page subscribed after the provider: a sign-out raised while Blazor is still announcing the reconnect must reach it last.
    [TestMethod]
    public async Task AReconnectWhoseSessionEndedUnheardReplacesThePageWithTheSessionEndedMessage()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, settings: new Dictionary<string, string> { ["Session:RevalidationInterval"] = "01:00:00" });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var user = (await circuit.Authentication.GetAuthenticationStateAsync()).User;
        await using var page = await RenderedPage.RenderAsync<Routes>(circuit, "/inventory");
        Assert.Contains(Resource, WebUtility.HtmlDecode(await page.HtmlAsync()), "The rows must be on screen before the reconnect.");
        await TestCircuit.RevokeWithoutPushAsync(factory.Services, (await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken)).UserId, TestContext.CancellationToken);

        circuit.Reconnect(user);
        await page.SettleAsync();
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(DomainErrorTranslator.SessionEnded.Text, html);
        Assert.DoesNotContain($"data-testid=\"{TestIds.InventoryTitle}\"", html);
        Assert.IsFalse((await circuit.Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false);
    }

    [TestMethod]
    public async Task AReconnectAfterAHeardSignOutKeepsTheSessionEndedMessage()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, settings: new Dictionary<string, string> { ["Session:RevalidationInterval"] = "01:00:00" });
        using var signsOut = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(signsOut, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var user = (await circuit.Authentication.GetAuthenticationStateAsync()).User;
        await using var page = await RenderedPage.RenderAsync<Routes>(circuit, "/inventory");
        await EntraSignIn.SignOutAsync(signsOut, TestContext.CancellationToken);
        await page.SettleAsync();
        Assert.Contains(DomainErrorTranslator.SessionEnded.Text, WebUtility.HtmlDecode(await page.HtmlAsync()), "Arranged: the push ended the page.");

        circuit.Reconnect(user);
        await page.SettleAsync();
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(DomainErrorTranslator.SessionEnded.Text, html);
        Assert.DoesNotContain($"data-testid=\"{TestIds.InventoryTitle}\"", html);
    }

    [TestMethod]
    public async Task WhenRevalidationEndsTheCircuitsSessionTheRowsOnScreenAreReplacedByTheSignInMessage()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, time, new Dictionary<string, string>
        {
            ["Session:Lifetime"] = "01:00:00",
            ["Session:RevalidationInterval"] = "00:00:00.200",
        });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        await using var page = await RenderedPage.RenderAsync<Routes>(circuit, "/inventory");
        Assert.Contains(Resource, WebUtility.HtmlDecode(await page.HtmlAsync()), "The rows must be on screen before the session ends.");
        var signedOut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        circuit.Authentication.AuthenticationStateChanged += _ => signedOut.TrySetResult();

        time.Advance(TimeSpan.FromHours(1));
        await signedOut.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("Your session ended. Sign in again.", html);
        Assert.Contains("target=\"_top\">Sign in again</a>", html);
        Assert.DoesNotContain(Resource, html);
    }

    [TestMethod]
    public async Task ASessionThatEndsAfterTheStatusLineLoadedReplacesTheGridWithTheSignInMessage()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        var inventory = Member().WithResource(Resource);
        await using var factory = CreateFactory(entra, inventory: inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var userId = int.Parse((await circuit.Authentication.GetAuthenticationStateAsync()).User.FindFirst("platform_user_id")!.Value, CultureInfo.InvariantCulture);
        // The user signs out elsewhere while the grid counts: the grid's next operation is refused.
        inventory.DuringFirstCount = () => factory.Services.GetRequiredService<IBackgroundOperationRunner>()
            .RunAsync<UserSessions>((sessions, ct) => sessions.RevokeAllAsync(userId, SessionEndReason.SignedOut, ct), TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("Your session ended. Sign in again.", html);
        Assert.DoesNotContain($"data-testid=\"{TestIds.InventoryGrid}\"", html);
        Assert.DoesNotContain(Resource, html);
        Assert.IsNull(inventory.DuringFirstCount, "The grid never counted, so the status line was not what refused.");
    }

    [TestMethod]
    public async Task TheHeaderSkipsARemovalRecordAndALineSaysWhatTheRemovalDeleted()
    {
        var subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
        var failed = InventoryScan.Start(subscription, "rg-a", DateTimeOffset.Parse("2026-12-05T10:00:00Z", CultureInfo.InvariantCulture));
        failed.Fail(0, InventoryScan.ScanErrorCode, DateTimeOffset.Parse("2026-12-05T10:01:00Z", CultureInfo.InvariantCulture));
        var removal = InventoryScan.RecordRemoval(subscription, "rg-b", 3, DateTimeOffset.Parse("2026-12-05T10:02:00Z", CultureInfo.InvariantCulture));
        var inventory = Member().WithResource(Resource).WithScan(failed).WithScan(removal);
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, settings: Configured("rg-a"), inventory: inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("The last scan of rg-a failed at <time datetime=\"2026-12-05T10:01:00Z\" title=\"2026-12-05 10:01:00 UTC\">Dec 5, 10:01 UTC</time>;", html);
        Assert.DoesNotContain("Read from Azure Resource Graph", html);
        Assert.Contains($"data-testid=\"{TestIds.InventoryRemovalLine}\"", html);
        Assert.Contains(">Removed 3 resources of rg-b at <time datetime=\"2026-12-05T10:02:00Z\" title=\"2026-12-05 10:02:00 UTC\">Dec 5, 10:02 UTC</time> (no longer a project environment or in Inventory:ResourceGroups). The count may include hidden types.</p>", html);
    }

    [TestMethod]
    public async Task TheRemovalLineNamesEveryGroupRemovedInTheSameRun()
    {
        var subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
        var at = DateTimeOffset.Parse("2026-12-05T10:02:00Z", CultureInfo.InvariantCulture);
        var inventory = Member().WithResource(Resource)
            .WithScan(InventoryScan.RecordRemoval(subscription, "rg-b", 3, at))
            .WithScan(InventoryScan.RecordRemoval(subscription, "rg-c", 9, at));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, settings: Configured("rg-a"), inventory: inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(">Removed 12 resources of rg-b, rg-c at <time datetime=\"2026-12-05T10:02:00Z\" title=\"2026-12-05 10:02:00 UTC\">Dec 5, 10:02 UTC</time> (no longer a project environment or in Inventory:ResourceGroups). The count may include hidden types.</p>", html);
    }

    [TestMethod]
    public async Task AConfiguredGroupTheLatestRunMissedShowsThatItCouldNotBeScannedBesideTheLatestScan()
    {
        var subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
        var inventory = Member().WithResource(Resource)
            .WithRun(Run("2026-12-05T10:00:00Z", finished: true))
            .WithRun(Run("2026-12-05T16:00:00Z", finished: true))
            .WithScan(Completed(subscription, "rg-a", "2026-12-05T10:00:00Z", inventoryRunId: 1))
            .WithScan(Completed(subscription, "rg-b", "2026-12-05T10:01:00Z", inventoryRunId: 1))
            .WithScan(Completed(subscription, "rg-b", "2026-12-05T16:01:00Z", inventoryRunId: 2));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, settings: Configured("rg-a"), inventory: inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("Read from Azure Resource Graph · last scan <time datetime=\"2026-12-05T16:01:00Z\" title=\"2026-12-05 16:01:00 UTC\">Dec 5, 16:01 UTC</time></p>", html);
        Assert.Contains($"data-testid=\"{TestIds.InventoryFailedScanLine}\"", html);
        Assert.Contains(">rg-a couldn't be scanned in the latest run; the list shows its data from <time datetime=\"2026-12-05T10:00:00Z\" title=\"2026-12-05 10:00:00 UTC\">Dec 5, 10:00 UTC</time>.</span>", html);
        Assert.Contains("intent=\"warning\"", html);
        Assert.DoesNotContain("intent=\"error\"", html);
    }

    [TestMethod]
    public async Task AConfiguredGroupNeverScannedIsInformationNotAnError()
    {
        var subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
        var inventory = Member().WithResource(Resource)
            .WithRun(Run("2026-12-05T16:00:00Z", finished: true))
            .WithScan(Completed(subscription, "rg-b", "2026-12-05T16:01:00Z", inventoryRunId: 1));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, settings: Configured("rg-new"), inventory: inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(">rg-new hasn't been scanned yet; the list has no data for it.</span>", html);
        Assert.Contains("intent=\"info\"", html);
        Assert.DoesNotContain("intent=\"error\"", html);
        Assert.DoesNotContain("intent=\"warning\"", html);
    }

    [TestMethod]
    public async Task AGroupScanningInTheCurrentRunShowsAsScanningAndNotAsUnscanned()
    {
        var subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
        var inventory = Member().WithResource(Resource)
            .WithRun(Run("2026-12-05T10:00:00Z", finished: true))
            .WithRun(Run("2026-12-05T16:00:00Z", finished: false))
            .WithScan(Completed(subscription, "rg-a", "2026-12-05T10:00:00Z", inventoryRunId: 1))
            .WithScan(InventoryScan.Start(subscription, "rg-a", DateTimeOffset.Parse("2026-12-05T16:00:00Z", CultureInfo.InvariantCulture), inventoryRunId: 2));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, settings: Configured("rg-a"), inventory: inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("Scanning rg-a since <time datetime=\"2026-12-05T16:00:00Z\" title=\"2026-12-05 16:00:00 UTC\">Dec 5, 16:00 UTC</time>…", html);
        Assert.DoesNotContain("couldn't be scanned", html);
    }

    private static InventoryRun Run(string startedAt, bool finished)
    {
        var time = DateTimeOffset.Parse(startedAt, CultureInfo.InvariantCulture);
        var run = InventoryRun.Start(Guid.NewGuid(), time);
        if (finished)
        {
            run.Finish(run.Version, time.AddMinutes(5));
        }

        return run;
    }

    private static InventoryScan Completed(Guid subscription, string resourceGroup, string at, int inventoryRunId)
    {
        var time = DateTimeOffset.Parse(at, CultureInfo.InvariantCulture);
        var scan = InventoryScan.Start(subscription, resourceGroup, time, inventoryRunId);
        scan.Complete(1, 0, time);
        return scan;
    }

    [TestMethod]
    public async Task TheRouterShowsThePermissionMessageWhenACircuitHasNoAppRole()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken, withoutRoles: true);

        await using var page = await RenderedPage.RenderAsync<Routes>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("You don't have permission to do this.", html);
        Assert.DoesNotContain("Sign in again</a>", html);
        Assert.DoesNotContain($"data-testid=\"{TestIds.InventoryTitle}\"", html);
        Assert.DoesNotContain(Resource, html);
    }

    private static Dictionary<string, string> Configured(string resourceGroup) => new()
    {
        ["Inventory:ResourceGroups:0:SubscriptionId"] = "00000000-0000-0000-0000-0000000000a1",
        ["Inventory:ResourceGroups:0:ResourceGroup"] = resourceGroup,
    };

    // The Refresh button's handler; HtmlRenderer has no events to click it with.
    private static Task PressRefreshAsync(Inventory page) =>
        (Task)typeof(Inventory).GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null)!;

    // The signed-in test user is a member of the project that maps the resources' group, so every role sees them.
    private static InMemoryInventory Member() =>
        new InMemoryInventory().WithProject("platform", [InMemoryInventory.DefaultGroup], Guid.Parse(LocalEntra.DefaultObjectId));

    private static WebHostFactory CreateFactory(LocalEntra entra, TimeProvider? time = null, IReadOnlyDictionary<string, string>? settings = null, InMemoryInventory? inventory = null)
    {
        inventory ??= Member().WithResource(Resource);
        return new WebHostFactory(localEntra: entra, timeProvider: time, settings: settings, configureServices: inventory.ReplaceRepositories);
    }
}
