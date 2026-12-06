using System.Globalization;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.WebTests;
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
}

/// <summary>
/// A fresh provider, web host and browser context per test: a sign-out stamps the in-memory user, and the fake clock
/// stands still, so a later sign-in of that user on a shared host would count as begun before the sign-out.
/// </summary>
public abstract class BrowserTest : IAsyncDisposable
{
    public const int DesktopWidth = 1280;
    public const int PhoneWidth = 390;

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

    private readonly List<IPage> _pages = [];
    private IBrowserContext? _context;
    private LocalOidcServer? _provider;
    private PlatformHost? _host;
    private InMemoryInventory? _inventory;

    public TestContext TestContext { get; set; } = null!;

    internal LocalOidcServer Provider => _provider ?? throw new InvalidOperationException("Call OpenAsync first.");

    internal PlatformHost Host => _host ?? throw new InvalidOperationException("Call OpenAsync first.");

    internal InMemoryInventory Inventory => _inventory ?? throw new InvalidOperationException("Call OpenAsync first.");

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

    internal async Task<IPage> OpenAsync(int width, ColorScheme colorScheme = ColorScheme.Light)
    {
        var inventory = _inventory = new InMemoryInventory();
        foreach (var (name, type) in Seeded)
        {
            inventory.WithResource(name, type);
        }

        _provider = new LocalOidcServer();
        _provider.StartServer();
        // Starts at the real time: the browser judges cookie expiry by its own clock.
        _host = new PlatformHost(_provider, inventory, new FakeTimeProvider(DateTimeOffset.UtcNow));
        _host.StartServer();
        Assert.AreEqual(string.Empty, _host.UnsafeSettings());

        var browser = await Browser.GetAsync();
        _context = await browser.NewContextAsync(new()
        {
            ViewportSize = new() { Width = width, Height = width == PhoneWidth ? 844 : 800 },
            DeviceScaleFactor = 1,
            Locale = "en-US",
            TimezoneId = "UTC",
            ColorScheme = colorScheme,
            ReducedMotion = ReducedMotion.Reduce,
        });
        _context.SetDefaultTimeout(15_000);
        await _context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true, Sources = false });
        return await NewTabAsync();
    }

    internal async Task<IPage> NewTabAsync()
    {
        var page = await Context.NewPageAsync();
        _pages.Add(page);
        return page;
    }

    internal async Task SignInAsync(IPage page, string user)
    {
        await page.GotoAsync(new Uri(Host.Root, "inventory").AbsoluteUri);
        await page.WaitForURLAsync(url => url.StartsWith(Provider.AuthorizeEndpoint + "?", StringComparison.Ordinal));
        // The provider's picker is not a platform page, so it has no test IDs; its buttons are named by the user key.
        await page.Locator($"button[name='user'][value='{user}']").ClickAsync();
        await page.WaitForURLAsync(url => url.StartsWith(Host.Root.AbsoluteUri, StringComparison.Ordinal) && !url.Contains("/signin-oidc", StringComparison.Ordinal));
        Assert.ContainsSingle(
            uri => uri.GetLeftPart(UriPartial.Path) == Provider.TokenEndpoint,
            Host.ProviderCalls,
            "One code redemption through the provider-only handler; none means MSAL bypassed it and the leak check saw none of MSAL's calls.");
    }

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

    internal static async Task WaitForInventoryRowsAsync(IPage page)
    {
        if (IsPhone(page))
        {
            await Assertions.Expect(page.GetByTestId(TestIds.InventoryCards).GetByRole(AriaRole.Listitem)).ToHaveCountAsync(SeededResources.Length);
            return;
        }

        // The header row plus one per resource; QuickGrid's hidden placeholder rows have no role for the browser.
        var rows = page.GetByTestId(TestIds.InventoryGrid).GetByRole(AriaRole.Row);
        await Assertions.Expect(rows).ToHaveCountAsync(SeededResources.Length + 1);
    }

    /// <summary>The visible list's entry for a resource: a grid row on a desktop, a card under the shell's breakpoint.</summary>
    internal static ILocator InventoryItem(IPage page, string resource) =>
        (IsPhone(page)
            ? page.GetByTestId(TestIds.InventoryCards).GetByRole(AriaRole.Listitem)
            : page.GetByTestId(TestIds.InventoryGrid).GetByRole(AriaRole.Row))
        .Filter(new() { HasText = resource });

    /// <summary>A link of the side nav or its drawer copy; the Inventory breadcrumb has a Home link too.</summary>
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
            case Screen.AccessDenied:
                await SignInAsync(page, "roleless");
                await WaitForPathAsync(page, "/access-denied");
                await Assertions.Expect(page.GetByTestId(TestIds.AccessDeniedTitle)).ToBeVisibleAsync();
                break;
            case Screen.SignedOut:
                await SignInAsync(page, "viewer");
                await WaitForInventoryRowsAsync(page);
                await OpenProfileMenuAsync(page);
                await page.GetByTestId(TestIds.SignOut).ClickAsync();
                await WaitForPathAsync(page, "/signed-out");
                await Assertions.Expect(page.GetByTestId(TestIds.SignedOutTitle)).ToBeVisibleAsync();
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
