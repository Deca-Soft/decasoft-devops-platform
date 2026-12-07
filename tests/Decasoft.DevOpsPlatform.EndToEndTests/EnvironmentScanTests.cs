using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>The inventory sync job runs in the host, over in-memory rows and a reader that stands in for Resource Graph.</summary>
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class EnvironmentScanTests : BrowserTest
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AnEnvironmentAddedOnProjectsIsScannedByScanNowAndItsResourcesAppear(int width)
    {
        var store = new FakeInventoryStore();
        var finished = new SyncFinished();
        var page = await OpenAsync(
            width,
            settings: new Dictionary<string, string> { ["Inventory:ScanOnStart"] = "false" },
            configureServices: services => RunTheSyncOver(services, store, finished));
        await SignInAsync(page, "admin");
        await page.GotoAsync(new Uri(Host.Root, "projects").AbsoluteUri);
        var platform = ProjectCard(page, "platform");
        await ChooseProjectActionAsync(page, platform, "Add environment");
        var dialog = ProjectsDialog(page);
        await FillAsync(dialog, 0, "Orders");
        await FillAsync(dialog, 1, WebTests.InMemoryInventory.Subscription.ToString("D"));
        await FillAsync(dialog, 2, "rg-orders");
        await FooterButton(dialog, "Add environment").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(EnvironmentRow(platform, "rg-orders").GetByTestId(TestIds.ProjectNotScanned)).ToHaveTextAsync("Not scanned yet");

        await page.GotoAsync(new Uri(Host.Root, "inventory").AbsoluteUri);
        await page.GetByTestId(TestIds.InventoryScanNow).ClickAsync();
        await finished.Task.WaitAsync(Patience, TestContext.CancellationToken);
        await page.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex(@"^\s*Refresh\s*$") }).ClickAsync();

        await WaitForInventoryRowsAsync(page, 2);
        await Expect(InventoryItem(page, "rg-orders-0")).ToHaveCountAsync(1);
        await Expect(InventoryItem(page, "rg-orders-1")).ToHaveCountAsync(1);
        await page.GotoAsync(new Uri(Host.Root, "projects").AbsoluteUri);
        await Expect(EnvironmentRow(ProjectCard(page, "platform"), "rg-orders")).ToHaveCountAsync(1);
        await AssertStaysAbsentAsync(page.GetByTestId(TestIds.ProjectNotScanned), TimeSpan.FromSeconds(1));
    }

    // The push reaches every circuit of the host; no tab presses Refresh, and the frozen clock keeps the fallback checks still.
    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task ScanNowInOneBrowserUpdatesTheInventoryInEveryBrowserThatHasItOpen(int width)
    {
        var store = new FakeInventoryStore();
        // The store answers the pages' reads, so the Viewer's membership of the project that maps the group is set there too.
        store.Environments.Add((1, new InventoryGroupKey(WebTests.InMemoryInventory.Subscription, WebTests.InMemoryInventory.DefaultGroup)));
        store.Members.Add((1, ViewerObjectId));
        var azure = new GatedReader(new FakeGroupsInventoryReader(new Dictionary<string, int> { [WebTests.InMemoryInventory.DefaultGroup] = 2 }));
        var admin = await OpenAsync(
            width,
            settings: new Dictionary<string, string> { ["Inventory:ScanOnStart"] = "false" },
            configureServices: services => RunTheSyncOver(services, store, new SyncFinished(), azure));
        await SignInAsync(admin, "admin");
        await Expect(admin.GetByTestId(TestIds.InventoryEmpty)).ToBeVisibleAsync();
        var viewer = await OpenAnotherBrowserAsync(width);
        await SignInAsync(viewer, "viewer");
        await Expect(viewer.GetByTestId(TestIds.InventoryEmpty)).ToBeVisibleAsync();

        await admin.GetByTestId(TestIds.InventoryScanNow).ClickAsync();
        await Expect(admin.GetByTestId(TestIds.InventoryScanLine)).ToHaveTextAsync("Scanning… the list updates when it finishes.");
        await AttachAsync($"scanning-admin-{width}.png", path => admin.ScreenshotAsync(new() { Path = path, FullPage = true }));
        azure.Open();

        foreach (var page in new[] { admin, viewer })
        {
            await WaitForInventoryRowsAsync(page, 2);
            await Expect(InventoryItem(page, "rg-test-0")).ToHaveCountAsync(1);
            await Expect(InventoryItem(page, "rg-test-1")).ToHaveCountAsync(1);
            await Expect(page.GetByTestId(TestIds.InventoryScanLine)).ToContainTextAsync("Read from Azure Resource Graph · last scan");
        }

        await Expect(admin.GetByTestId(TestIds.InventoryScanNow)).ToHaveTextAsync("Scan now");
        await Expect(admin.GetByTestId(TestIds.InventoryScanNow)).Not.ToHaveAttributeAsync("aria-disabled", "true");
        await AttachAsync($"updated-admin-{width}.png", path => admin.ScreenshotAsync(new() { Path = path, FullPage = true }));
        await AttachAsync($"updated-viewer-{width}.png", path => viewer.ScreenshotAsync(new() { Path = path, FullPage = true }));
    }

    [TestMethod]
    public async Task NotConfiguredShowsOnlyWhileNoGroupIsInventoried()
    {
        var page = await OpenScreenAsync(Screen.InventoryNotConfigured, DesktopWidth);
        var badge = page.GetByTestId(TestIds.InventoryNotConfigured);
        var scanNow = page.GetByTestId(TestIds.InventoryScanNow);

        await Expect(badge).ToContainTextAsync("Not configured");
        await Expect(page.GetByTestId(TestIds.InventoryScanLine)).ToHaveTextAsync("No resource group is inventoried yet. An Admin adds them as project environments.");
        await Expect(scanNow).ToHaveAttributeAsync("aria-disabled", "true");
        Inventory.Projects.Seed("orders", new InventoryGroupKey(WebTests.InMemoryInventory.Subscription, WebTests.InMemoryInventory.DefaultGroup));
        await page.ReloadAsync();
        await WaitForInventoryRowsAsync(page);

        await AssertStaysAbsentAsync(badge, TimeSpan.FromSeconds(1));
        await Expect(scanNow).Not.ToHaveAttributeAsync("aria-disabled", "true");
    }

    // The host's job with every store it writes to in memory, and by default two resources in rg-orders; any other group reads as empty.
    private static void RunTheSyncOver(IServiceCollection services, FakeInventoryStore store, SyncFinished finished, IInventoryReader? azure = null)
    {
        services.RemoveAll<IInventoryItemRepository>();
        services.RemoveAll<IInventoryScanRepository>();
        services.RemoveAll<IInventoryRunRepository>();
        services.RemoveAll<IInventoryRemovalRefusalRepository>();
        services.RemoveAll<IAuditEntryRepository>();
        services.RemoveAll<IUnitOfWork>();
        services.RemoveAll<IInventoryReader>();
        services.RemoveAll<JobLeases>();
        services.AddSingleton<IInventoryItemRepository>(store);
        services.AddSingleton<IInventoryScanRepository>(store);
        services.AddSingleton<IInventoryRunRepository>(store);
        services.AddSingleton<IInventoryRemovalRefusalRepository>(store);
        services.AddSingleton<IAuditEntryRepository>(store);
        services.AddSingleton<IUnitOfWork>(store);
        services.AddSingleton(azure ?? new FakeGroupsInventoryReader(new Dictionary<string, int> { ["rg-orders"] = 2 }));
        services.AddSingleton(sp => TestLeases.For(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ILoggerProvider>(finished);
    }

    private static ILocator EnvironmentRow(ILocator card, string resourceGroup) =>
        card.GetByTestId(TestIds.ProjectEnvironment).Filter(new() { HasText = $"{resourceGroup} · subscription" });

    // The Fluent text input keeps its native input in its open shadow root; the value reaches the circuit on change, at blur.
    private static async Task FillAsync(ILocator form, int field, string value)
    {
        var input = form.Locator("fluent-text-input").Nth(field).Locator("input");
        await input.FillAsync(value);
        await input.BlurAsync();
    }

    private static ILocator FooterButton(ILocator dialog, string text) =>
        dialog.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex($@"^\s*{Regex.Escape(text)}\s*$") });

    // Holds the scan at Resource Graph until the test has seen the page wait for it.
    private sealed class GatedReader(IInventoryReader inner) : IInventoryReader
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open() => _open.TrySetResult();

        public async Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken)
        {
            await _open.Task.WaitAsync(cancellationToken);
            return await inner.ReadPageAsync(scope, continuationToken, cancellationToken);
        }
    }

    // Completes when the job logs the end of a run: the in-memory store isn't safe to read while the job writes to it.
    private sealed class SyncFinished : ILoggerProvider, ILogger
    {
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Task => _finished.Task;

        public ILogger CreateLogger(string categoryName) =>
            categoryName.EndsWith(".InventorySyncJob", StringComparison.Ordinal) ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (formatter(state, exception).StartsWith("Inventory sync finished", StringComparison.Ordinal))
            {
                _finished.TrySetResult();
            }
        }

        public void Dispose()
        {
        }
    }
}
