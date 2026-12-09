using System.Globalization;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Projects;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Playwright;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

public enum ShellState
{
    ProfileMenuOpen,
    DrawerOpen,
    DarkDs,
}

public enum Screen
{
    InventoryAdmin,
    InventoryViewer,
    AccessDenied,
    SignedOut,

    /// <summary>With a second project nobody signed in belongs to, sharing the first one's group, and an unmapped group (<see cref="BrowserTest.SeedScope"/>).</summary>
    InventoryScopeAdmin,
    InventoryScopeApprover,
    InventoryScopeRequester,

    /// <summary>A Viewer who is a member of no project.</summary>
    InventoryEmpty,
    Projects,

    /// <summary>The Settings page as an Admin, platform execution off (DOP-170).</summary>
    Settings,

    /// <summary>The Projects page with the Add environment dialog open on the billing project.</summary>
    ProjectsDialog,

    /// <summary>The Add member dialog on the billing project, "ana" typed and two people found.</summary>
    ProjectsMemberSearch,

    /// <summary>An Admin when no project has an environment and nothing is configured: the rows an earlier scan left stay, unmapped.</summary>
    InventoryNotConfigured,

    /// <summary>The Add environment dialog on the billing project with the resource group list open.</summary>
    ProjectsScopePicker,

    /// <summary>The Requester's two requests (<see cref="BrowserTest.SeedRequestsAsync"/>).</summary>
    MyRequests,

    /// <summary>The new request form with the platform project's dev environment chosen.</summary>
    NewRequest,

    /// <summary>The Requester's submitted dev request, as the Requester sees it.</summary>
    RequestRequester,

    /// <summary>The Requester's dev request once an approver approved it, with Mark as run offered.</summary>
    RequestApproved,
    RequestVerified,

    /// <summary>The Requester's dev request whose check after the run found a difference, with Retry and Fix as new version offered.</summary>
    RequestFailed,

    /// <summary>The Requester's draft whose preview Azure refused: the actions and the reason Submit is missing under the header.</summary>
    RequestPreviewFailed,

    /// <summary>The Approver's inbox with both seeded requests, the oldest open.</summary>
    Approvals,

    /// <summary>The Approver's inbox once they approved the seeded dev request: the production one awaiting a decision, the dev one ready to run.</summary>
    ApprovalsReadyToRun,

    /// <summary>The Approver's notification panel open over the inbox: an unread approval item and a read one (<see cref="BrowserTest.SeedNotificationsAsync"/>).</summary>
    Notifications,

    /// <summary>The Approver's Home: both seeded requests awaiting their decision and the two notifications about them.</summary>
    HomeApprover,

    /// <summary>
    /// The Requester's Home: their approved dev request ready to run, two drafts of theirs to act on, one whose preview failed,
    /// beside their submitted production request, and no notifications.
    /// </summary>
    HomeRequester,

    /// <summary>The Viewer's Home: no request sections.</summary>
    HomeViewer,

    /// <summary>
    /// The Approver's Execution page: a dev request ready to run, the seeded dev request failed after its run and open beside the
    /// lists with its run history, and another verified.
    /// </summary>
    Execution,
}

/// <summary>
/// A fresh provider, web host and browser context per test: a sign-out stamps the in-memory user, and the fake clock
/// stands still, so a later sign-in of that user on a shared host would count as begun before the sign-out.
/// </summary>
public abstract partial class BrowserTest : IAsyncDisposable
{
    public const int DesktopWidth = 1280;
    public const int PhoneWidth = 390;
    public const int ShortHeight = 650;

    // The app's breakpoint (FluentLayout's MobileBreakdownWidth and the card list).
    public const int ShellBreakpoint = 640;

    // One resource per type chip, plus a name long enough that the grid must cut it short.
    internal const string LongResourceName = "app-invoicing-westeurope-production-blue-green-deployment-slot-0001";

    internal static readonly (string Name, string Type)[] Seeded =
    [
        ("app-orders", "Microsoft.Web/sites"),
        (LongResourceName, "Microsoft.Web/sites"),
        ("app-portal", "Microsoft.Web/sites"),
        ("func-billing", "Microsoft.Web/sites"),
        ("func-reports", "Microsoft.Web/sites"),
        ("kv-platform", "Microsoft.KeyVault/vaults"),
        ("plan-shared", "Microsoft.Web/serverFarms"),
        ("sql-orders", "Microsoft.Sql/servers"),
        ("stplatformdata", "Microsoft.Storage/storageAccounts"),
        ("web-catalog", "Microsoft.Web/sites"),
    ];

    internal static readonly string[] SeededResources = [.. Seeded.Select(resource => resource.Name)];

    // The local provider's users (tools/LocalOidc/TestUsers.cs): the Requester and the Viewer are members of the project
    // that maps the seeded resources' group, so every role sees them.
    internal static readonly Guid RequesterObjectId = Guid.Parse("10000000-0000-0000-0000-000000000003");
    internal static readonly Guid ViewerObjectId = Guid.Parse("10000000-0000-0000-0000-000000000004");

    internal const string OtherProjectResource = "app-billing-api";
    internal const string UnmappedResource = "stsandbox01";

    private readonly List<IPage> _pages = [];
    private readonly List<IBrowserContext> _otherContexts = [];
    private IBrowserContext? _context;
    private LocalOidcServer? _provider;
    private PlatformHost? _host;
    private InMemoryInventory? _inventory;
    private FakeTimeProvider? _clock;

    public TestContext TestContext { get; set; } = null!;

    internal LocalOidcServer Provider => _provider ?? throw new InvalidOperationException("Call OpenAsync first.");

    internal PlatformHost Host => _host ?? throw new InvalidOperationException("Call OpenAsync first.");

    internal InMemoryInventory Inventory => _inventory ?? throw new InvalidOperationException("Call OpenAsync first.");

    /// <summary>The host's clock: it stands still unless a test moves it.</summary>
    internal FakeTimeProvider Clock => _clock ?? throw new InvalidOperationException("Call OpenAsync first.");

    internal IBrowserContext Context => _context ?? throw new InvalidOperationException("Call OpenAsync first.");

    internal string ArtifactsDirectory
    {
        get
        {
            var name = string.Concat((TestContext.TestDisplayName ?? TestContext.TestName ?? "test").Select(c => char.IsLetterOrDigit(c) ? c : '_'));
            var directory = Path.Combine(EndToEnd.RunDirectory, name);
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    /// <summary>One folder per run for the visual tests' screenshots, so a checked run can be approved as a whole.</summary>
    internal static string ScreensDirectory
    {
        get
        {
            var directory = Path.Combine(EndToEnd.RunDirectory, "screens");
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    [TestInitialize]
    public void RequireEnabled() => EndToEnd.RequireEnabled();

    [TestCleanup]
    public async Task KeepEvidenceOfAFailureAsync()
    {
        if (_context is null)
        {
            return;
        }

        // Checked after every test, not only after sign-in: a screen can reach out at any point.
        var leaks = _host?.Leaks() ?? string.Empty;
        if (leaks.Length == 0 && TestContext.CurrentTestOutcome is UnitTestOutcome.Passed or UnitTestOutcome.Inconclusive)
        {
            await _context.Tracing.StopAsync();
            return;
        }

        for (var i = 0; i < _pages.Count; i++)
        {
            var page = _pages[i];
            if (!page.IsClosed)
            {
                await TryAttachAsync($"failure-tab{i + 1}.png", path => page.ScreenshotAsync(new() { Path = path, FullPage = true }));
            }
        }

        await TryAttachAsync("trace.zip", path => _context.Tracing.StopAsync(new() { Path = path }));
        Assert.AreEqual(string.Empty, leaks, "The web host tried to leave this machine.");
    }

    // Evidence is best effort: a hung page times out its screenshot, and that must not cost the trace or the leak check.
    private async Task TryAttachAsync(string fileName, Func<string, Task> write)
    {
        try
        {
            await AttachAsync(fileName, write);
        }
        catch (Exception exception) when (exception is PlaywrightException or TimeoutException or IOException)
        {
            TestContext.WriteLine($"No {fileName}: {exception.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var context in _otherContexts)
        {
            await context.DisposeAsync();
        }

        if (_context is not null)
        {
            await _context.DisposeAsync();
        }

        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    internal async Task<IPage> OpenAsync(
        int width,
        ColorScheme colorScheme = ColorScheme.Light,
        string timeZoneId = "UTC",
        IReadOnlyDictionary<string, string>? settings = null,
        Action<IServiceCollection>? configureServices = null,
        IPreviewService? previews = null)
    {
        var inventory = _inventory = new InMemoryInventory();
        foreach (var (name, type) in Seeded)
        {
            inventory.WithResource(name, type);
        }

        inventory.WithProject("platform", [InMemoryInventory.DefaultGroup], ViewerObjectId);
        // Picked from the directory, so the Projects screen shows a member by name beside one added by object ID.
        inventory.Projects.AddMember(inventory.Projects.Projects.Single(p => p.Key == "platform"), RequesterObjectId, "Local Requester", "requester@local-oidc.invalid");

        // Starts at the real time: the browser judges cookie expiry by its own clock.
        _clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        _provider = new LocalOidcServer(_clock);
        _provider.StartServer();
        _host = new PlatformHost(_provider, inventory, _clock, settings, configureServices, previews);
        _host.StartServer();
        Assert.AreEqual(string.Empty, _host.UnsafeSettings());

        _context = await NewContextAsync(width, colorScheme, timeZoneId);
        await _context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true, Sources = false });
        return await NewTabAsync();
    }

    /// <summary>A second browser on the same host: its own cookies, so another person signs in there.</summary>
    internal async Task<IPage> OpenAnotherBrowserAsync(int width)
    {
        var context = await NewContextAsync(width, ColorScheme.Light, "UTC");
        _otherContexts.Add(context);
        var page = await context.NewPageAsync();
        _pages.Add(page);
        return page;
    }

    private static async Task<IBrowserContext> NewContextAsync(int width, ColorScheme colorScheme, string timeZoneId)
    {
        var browser = await Browser.GetAsync();
        var context = await browser.NewContextAsync(new()
        {
            ViewportSize = new() { Width = width, Height = width == PhoneWidth ? 844 : 800 },
            DeviceScaleFactor = 1,
            Locale = "en-US",
            TimezoneId = timeZoneId,
            ColorScheme = colorScheme,
            ReducedMotion = ReducedMotion.Reduce,
        });
        context.SetDefaultTimeout(15_000);
        return context;
    }

    internal async Task<IPage> NewTabAsync()
    {
        var page = await Context.NewPageAsync();
        _pages.Add(page);
        return page;
    }

    internal Task SignInAsync(IPage page, string user) => Provider.SignInAsync(page, Host.Root, Host.Boundary, user);

    /// <summary>Any query string allowed: the cookie handler adds a ReturnUrl to the access-denied redirect.</summary>
    internal Task WaitForPathAsync(IPage page, string path) =>
        page.WaitForURLAsync(url => url.StartsWith(Host.Root.AbsoluteUri, StringComparison.Ordinal) && new Uri(url).AbsolutePath == path);

    // An absence is true at any instant, so once gone it is watched for a while: something drawn a moment later still fails.
    internal static async Task AssertStaysAbsentAsync(ILocator locator, TimeSpan period)
    {
        await Assertions.Expect(locator).ToHaveCountAsync(0);
        try
        {
            await locator.WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = (float)period.TotalMilliseconds });
        }
        catch (TimeoutException)
        {
            return;
        }

        Assert.Fail($"{locator} was drawn within {period.TotalSeconds} s of being absent.");
    }

    internal static bool IsPhone(IPage page) => page.ViewportSize is { Width: < ShellBreakpoint };

    /// <summary>
    /// A resource in a second project's group, nobody signed in a member of it, and one in a group no project maps. The
    /// second project also maps the seeded resources' group, so that group is shared.
    /// </summary>
    internal void SeedScope() =>
        Inventory
            .WithResource(OtherProjectResource, "Microsoft.Web/sites", "rg-billing")
            .WithResource(UnmappedResource, "Microsoft.Storage/storageAccounts", "rg-sandbox")
            .WithProject("billing", ["rg-billing", InMemoryInventory.DefaultGroup]);

    internal static async Task WaitForInventoryRowsAsync(IPage page, int? resources = null)
    {
        var expected = resources ?? SeededResources.Length;
        if (IsPhone(page))
        {
            await Assertions.Expect(page.GetByTestId(TestIds.InventoryCards).GetByRole(AriaRole.Listitem)).ToHaveCountAsync(expected);
        }
        else
        {
            // The header row plus one per resource; QuickGrid's hidden placeholder rows have no role for the browser.
            var rows = page.GetByTestId(TestIds.InventoryGrid).GetByRole(AriaRole.Row);
            await Assertions.Expect(rows).ToHaveCountAsync(expected + 1);
        }

        // The rows first show in UTC and again once the page reads the browser's zone, which every test context sets.
        await Assertions.Expect(page.Locator("time").Filter(new() { HasTextRegex = UtcFallback() })).ToHaveCountAsync(0);
    }

    [GeneratedRegex(" UTC$")]
    private static partial Regex UtcFallback();

    /// <summary>The visible list's entry for a resource: a grid row on a desktop, a card under the shell's breakpoint.</summary>
    internal static ILocator InventoryItem(IPage page, string resource) =>
        (IsPhone(page)
            ? page.GetByTestId(TestIds.InventoryCards).GetByRole(AriaRole.Listitem)
            : page.GetByTestId(TestIds.InventoryGrid).GetByRole(AriaRole.Row))
        .Filter(new() { HasText = resource });

    /// <summary>A link of the side nav or its drawer copy; the Inventory breadcrumb has a Home link too.</summary>
    internal static ILocator ProjectCard(IPage page, string name) =>
        page.GetByTestId(TestIds.ProjectCard).Filter(new() { Has = page.GetByRole(AriaRole.Heading, new() { Name = name, Exact = true }) });

    internal static ILocator ProjectsDialog(IPage page) =>
        page.Locator("fluent-dialog").Filter(new() { Has = page.GetByTestId(TestIds.ProjectsDialog) });

    /// <summary>Where the dialog's box starts: the native dialog inside the Fluent element's shadow root.</summary>
    internal static Task<double> DialogTopAsync(ILocator dialog) =>
        dialog.EvaluateAsync<double>("host => host.shadowRoot.querySelector('dialog').getBoundingClientRect().top");

    internal static async Task<double> TopAsync(ILocator element) =>
        (await element.BoundingBoxAsync() ?? throw new InvalidOperationException("The element is not rendered.")).Y;

    /// <summary>The text box of a Projects dialog field: inside a Fluent text input's open shadow root, or a native input for a field with a list.</summary>
    internal static ILocator FieldInput(ILocator dialog, string field) =>
        dialog.Locator($"input[data-field='{field}'], [data-field='{field}'] input");

    /// <summary>A Fluent text input reports its value at blur.</summary>
    internal static async Task FillAsync(ILocator dialog, string field, string value)
    {
        var input = FieldInput(dialog, field);
        await input.FillAsync(value);
        await input.BlurAsync();
    }

    /// <summary>The dialog shows, and its subscription and group lists have been read (or have failed).</summary>
    internal static async Task WaitForScopeListsAsync(ILocator dialog)
    {
        await Assertions.Expect(dialog.GetByTestId(TestIds.ProjectsDialog)).ToBeVisibleAsync();
        await Assertions.Expect(dialog.GetByTestId(TestIds.ScopesLoading)).ToHaveCountAsync(0);
    }

    /// <summary>A card's own action: beside its title from 640 px up, in its overflow menu below.</summary>
    internal static async Task ChooseProjectActionAsync(IPage page, ILocator card, string action)
    {
        if (IsPhone(page))
        {
            await card.GetByTestId(TestIds.ProjectActions).First.ClickAsync();
            await page.Locator(".overflow-panel:popover-open").GetByRole(AriaRole.Button, new() { Name = action, Exact = true }).ClickAsync();
            return;
        }

        var testId = action switch
        {
            "Add environment" => TestIds.ProjectAddEnvironment,
            "Add member" => TestIds.ProjectAddMember,
            _ => null,
        };
        var button = testId is null
            ? card.Locator(".project-head fluent-button").Filter(new() { HasText = action })
            : card.GetByTestId(testId);
        await button.ClickAsync();
    }

    internal static ILocator NavLink(IPage page, string name) =>
        page.Locator(".fluent-nav").GetByRole(AriaRole.Link, new() { Name = name, Exact = true });

    internal static async Task OpenProfileMenuAsync(IPage page)
    {
        await page.GetByTestId(TestIds.ProfileMenu).ClickAsync();
        await Assertions.Expect(page.GetByTestId(TestIds.SignOut)).ToBeVisibleAsync();
    }

    internal async Task<IPage> OpenScreenAsync(Screen screen, int width)
    {
        var page = await OpenAsync(width);
        switch (screen)
        {
            case Screen.InventoryAdmin:
                await SignInAsync(page, "admin");
                await WaitForInventoryRowsAsync(page);
                break;
            case Screen.InventoryViewer:
                await SignInAsync(page, "viewer");
                await WaitForInventoryRowsAsync(page);
                break;
            case Screen.InventoryNotConfigured:
                Inventory.Projects.RemoveEnvironments();
                await SignInAsync(page, "admin");
                await WaitForInventoryRowsAsync(page);
                break;
            case Screen.AccessDenied:
                await SignInAsync(page, "roleless");
                await WaitForPathAsync(page, "/access-denied");
                await Assertions.Expect(page.GetByTestId(TestIds.AccessDeniedTitle)).ToBeVisibleAsync();
                break;
            case Screen.InventoryScopeAdmin:
                SeedScope();
                await SignInAsync(page, "admin");
                await WaitForInventoryRowsAsync(page, SeededResources.Length + 2);
                break;
            case Screen.InventoryScopeApprover:
                SeedScope();
                await SignInAsync(page, "approver");
                await WaitForInventoryRowsAsync(page, SeededResources.Length + 1);
                break;
            case Screen.InventoryScopeRequester:
                SeedScope();
                await SignInAsync(page, "requester");
                await WaitForInventoryRowsAsync(page);
                break;
            case Screen.InventoryEmpty:
                Inventory.Projects.RemoveMembers(ViewerObjectId);
                await SignInAsync(page, "viewer");
                await Assertions.Expect(page.GetByTestId(TestIds.InventoryEmpty)).ToBeVisibleAsync();
                break;
            case Screen.Settings:
                await SignInAsync(page, "admin");
                await page.GotoAsync(new Uri(Host.Root, "settings").AbsoluteUri);
                await Assertions.Expect(page.GetByTestId(TestIds.SettingsExecutionToggle)).ToBeVisibleAsync();
                break;
            case Screen.Projects:
                SeedScope();
                await SignInAsync(page, "admin");
                await WaitForInventoryRowsAsync(page, SeededResources.Length + 2);
                await page.GotoAsync(new Uri(Host.Root, "projects").AbsoluteUri);
                await Assertions.Expect(page.GetByTestId(TestIds.ProjectCard)).ToHaveCountAsync(2);
                break;
            case Screen.ProjectsDialog:
                SeedScope();
                await SignInAsync(page, "admin");
                await WaitForInventoryRowsAsync(page, SeededResources.Length + 2);
                await page.GotoAsync(new Uri(Host.Root, "projects").AbsoluteUri);
                await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
                await WaitForScopeListsAsync(ProjectsDialog(page));
                break;
            case Screen.ProjectsScopePicker:
                SeedScope();
                await SignInAsync(page, "admin");
                await WaitForInventoryRowsAsync(page, SeededResources.Length + 2);
                await page.GotoAsync(new Uri(Host.Root, "projects").AbsoluteUri);
                await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
                await WaitForScopeListsAsync(ProjectsDialog(page));
                await FieldInput(ProjectsDialog(page), ProjectField.ResourceGroup).ClickAsync();
                await Assertions.Expect(ProjectsDialog(page).GetByTestId(TestIds.FieldOptions).GetByRole(AriaRole.Option)).ToHaveCountAsync(4);
                // The pointer is left on the clicked input; its hover border would enter the image.
                await page.Mouse.MoveAsync(0, 0);
                break;
            case Screen.ProjectsMemberSearch:
                SeedScope();
                await SignInAsync(page, "admin");
                await WaitForInventoryRowsAsync(page, SeededResources.Length + 2);
                await page.GotoAsync(new Uri(Host.Root, "projects").AbsoluteUri);
                await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add member");
                await page.GetByTestId(TestIds.MemberSearch).FillAsync("ana");
                await Assertions.Expect(page.GetByTestId(TestIds.MemberOptions).GetByRole(AriaRole.Option)).ToHaveCountAsync(2);
                break;
            case Screen.SignedOut:
                await SignInAsync(page, "viewer");
                await WaitForInventoryRowsAsync(page);
                await OpenProfileMenuAsync(page);
                await page.GetByTestId(TestIds.SignOut).ClickAsync();
                await WaitForPathAsync(page, "/signed-out");
                await Assertions.Expect(page.GetByTestId(TestIds.SignedOutTitle)).ToBeVisibleAsync();
                break;
            case Screen.MyRequests or Screen.NewRequest or Screen.RequestRequester or Screen.RequestApproved or Screen.RequestVerified or Screen.RequestFailed or Screen.RequestPreviewFailed or Screen.Approvals or Screen.ApprovalsReadyToRun
                or Screen.Notifications or Screen.Execution:
                await OpenRequestScreenAsync(page, screen);
                break;
            case Screen.HomeApprover or Screen.HomeRequester or Screen.HomeViewer:
                await OpenHomeScreenAsync(page, screen);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(screen), screen, null);
        }

        return page;
    }

    internal static string ScreenName(Screen screen, int width) =>
        string.Create(CultureInfo.InvariantCulture, $"{screen}-{width}");

    internal async Task AttachAsync(string fileName, Func<string, Task> write)
    {
        var path = Path.Combine(ArtifactsDirectory, fileName);
        await write(path);
        TestContext.AddResultFile(path);
    }
}
