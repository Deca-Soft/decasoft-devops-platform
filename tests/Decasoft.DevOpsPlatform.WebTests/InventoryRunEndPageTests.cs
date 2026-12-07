using System.Globalization;
using System.Net;
using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.QuickGrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// The inventory page in a circuit of the real host, told by the host's notifier when a sync run ends. The tests publish
// from their own thread, as the job does from its loop.
[TestClass]
public sealed class InventoryRunEndPageTests
{
    private const string Resource = "app-visible-only-with-access";
    private const string Scanning = "Scanning… the list updates when it finishes.";
    private const string TakingLonger = "The scan is taking longer than usual. Press Refresh to check again.";
    private const string OldScanLine = "last scan <time datetime=\"2026-12-05T10:00:00Z\"";
    private const string NewScanLine = "last scan <time datetime=\"2026-12-05T16:01:00Z\"";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ARunEndReloadsTheListAndTheScanLineWithoutRefreshAndKeepsTheGridPage()
    {
        var inventory = Member().WithScan(Completed("2026-12-05T10:00:00Z"));
        for (var i = 0; i < 60; i++)
        {
            inventory.WithResource(string.Create(CultureInfo.InvariantCulture, $"app-{i:00}"));
        }

        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        await page.InvokeAsync(() => Pagination(inventoryPage).SetCurrentPageIndexAsync(1));
        Assert.AreEqual(50, inventory.PageRequests[^1].Page.StartIndex, "Arranged: the grid shows its second page.");
        inventory.WithScan(Completed("2026-12-05T16:01:00Z")).WithResource("app-59z");

        Notifier(factory).PublishRunEnded();
        await page.SettleAsync();
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(NewScanLine, html);
        Assert.DoesNotContain(OldScanLine, html);
        Assert.Contains("app-59z", html);
        Assert.AreEqual(50, inventory.PageRequests[^1].Page.StartIndex, "The reload stays on the page the user was reading.");
    }

    // The first load read the old scan record before the run ended; finishing after the reload, it must not put that back.
    [TestMethod]
    public async Task ARunEndDuringTheFirstLoadLeavesTheNewestDataOnScreen()
    {
        var inventory = Member().WithResource(Resource).WithScan(Completed("2026-12-05T10:00:00Z"));
        var firstLoadWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        inventory.DuringNextTypeList = async () =>
        {
            inventory.WithScan(Completed("2026-12-05T16:01:00Z")).WithResource("kv-added-by-the-scan", "Microsoft.KeyVault/vaults");
            firstLoadWaiting.SetResult();
            await release.Task;
        };
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, loaded) = await RenderedPage.StartRenderAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        Assert.IsTrue(firstLoadWaiting.Task.IsCompleted, "Arranged: the first load waits inside its type list read.");

        Notifier(factory).PublishRunEnded();
        await page.SettleAsync();
        release.SetResult();
        await loaded.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(NewScanLine, html);
        Assert.DoesNotContain(OldScanLine, html);
        Assert.Contains("<option value=\"Microsoft.KeyVault/vaults\"", html, "The type list is the reload's, not the first load's.");
    }

    [TestMethod]
    public async Task ARunEndAlreadySeenReadsNothingAgain()
    {
        var inventory = Member().WithResource(Resource);
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        var notifier = Notifier(factory);
        notifier.PublishRunEnded();
        await page.SettleAsync();
        var readsAfterTheReload = inventory.Reads;

        HearRunEnd(inventoryPage, notifier.LatestRunEnd);
        HearRunEnd(inventoryPage, notifier.LatestRunEnd - 1);
        await page.SettleAsync();

        Assert.AreEqual(readsAfterTheReload, inventory.Reads);
    }

    // A run in another process publishes nothing here. Its first group finishing is not the scan finishing: the page keeps
    // waiting until every group has a record of a run after the click that is no longer Running.
    [TestMethod]
    public async Task WithNoRunEndTheChecksReloadOnlyOnceEveryGroupHasFinishedInALaterRun()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var inventory = Member(InMemoryInventory.DefaultGroup, "rg-two").WithResource(Resource)
            .WithRun(Run(finished: true))
            .WithScan(Scan(InMemoryInventory.DefaultGroup, "2026-12-05T10:00:00Z", runId: 1))
            .WithScan(Scan("rg-two", "2026-12-05T10:01:00Z", runId: 1));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, time);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));
        Assert.Contains(Scanning, WebUtility.HtmlDecode(await page.HtmlAsync()));

        var nothingNew = await CheckAsync(page, time, inventory);
        var run = Run(finished: false);
        inventory.WithRun(run).WithScan(Scan(InMemoryInventory.DefaultGroup, "2026-12-05T16:00:00Z", runId: 2));
        var firstGroupDone = await CheckAsync(page, time, inventory);
        var stillRunning = Scan("rg-two", "2026-12-05T16:01:00Z", runId: 2, completed: false);
        inventory.WithScan(stillRunning);
        var lastGroupRunning = await CheckAsync(page, time, inventory);
        stillRunning.Complete(1, 0, DateTimeOffset.Parse("2026-12-05T16:01:00Z", CultureInfo.InvariantCulture));
        run.Finish(run.Version, DateTimeOffset.Parse("2026-12-05T16:02:00Z", CultureInfo.InvariantCulture));
        inventory.WithResource("app-added-by-the-scan");
        var everyGroupDone = await CheckAsync(page, time, inventory);
        var afterTheReload = await CheckAsync(page, time, inventory);

        Assert.IsTrue(nothingNew.Read && nothingNew.Html.Contains(Scanning, StringComparison.Ordinal), "No later run yet: the page waits.");
        Assert.IsTrue(firstGroupDone.Read && firstGroupDone.Html.Contains(Scanning, StringComparison.Ordinal), "rg-two's newest record is still the earlier run's.");
        Assert.IsTrue(lastGroupRunning.Read && lastGroupRunning.Html.Contains(Scanning, StringComparison.Ordinal), "rg-two is still Running.");
        Assert.DoesNotContain(Scanning, everyGroupDone.Html);
        Assert.Contains(NewScanLine, everyGroupDone.Html);
        Assert.Contains("app-added-by-the-scan", everyGroupDone.Html);
        Assert.IsFalse(afterTheReload.Read, "Once the scan finished, nothing is checked.");
    }

    // A group with no record at all (just added, never scanned) is unfinished until it gets one, so the checks run out.
    [TestMethod]
    public async Task AfterThreeMinutesTheChecksStopAndThePageSaysToPressRefresh()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var inventory = Member(InMemoryInventory.DefaultGroup, "rg-new").WithResource(Resource)
            .WithRun(Run(finished: true))
            .WithScan(Scan(InMemoryInventory.DefaultGroup, "2026-12-05T10:00:00Z", runId: 1));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, time);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));
        inventory.WithRun(Run(finished: true)).WithScan(Scan(InMemoryInventory.DefaultGroup, "2026-12-05T16:01:00Z", runId: 2));

        var checks = new List<(bool Read, string Html)>();
        for (var check = 0; check < 6; check++)
        {
            checks.Add(await CheckAsync(page, time, inventory));
        }

        var readsAfterThreeMinutes = inventory.Reads;
        time.Advance(TimeSpan.FromMinutes(10));
        await page.SettleAsync();

        Assert.IsTrue(checks.All(c => c.Read), "One check every 30 seconds for 3 minutes.");
        Assert.IsTrue(checks.Take(5).All(c => c.Html.Contains(Scanning, StringComparison.Ordinal)), "rg-new has no record, so the scan isn't finished.");
        Assert.Contains(TakingLonger, checks[^1].Html);
        Assert.DoesNotContain(Scanning, checks[^1].Html);
        Assert.AreEqual(readsAfterThreeMinutes, inventory.Reads, "Nothing is checked after 3 minutes.");
    }

    [TestMethod]
    public async Task WithNoScanPendingThePageChecksNothing()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var inventory = Member().WithResource(Resource);
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, time);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var readsAfterTheLoad = inventory.Reads;

        for (var check = 0; check < 10; check++)
        {
            time.Advance(CheckInterval);
            await page.SettleAsync();
        }

        Assert.AreEqual(readsAfterTheLoad, inventory.Reads);
    }

    // The notifier is a Singleton holding each open page's handler: a page that didn't let go would leak its circuit.
    [TestMethod]
    public async Task AClosedPageLetsGoOfTheNotifierAndItsCheckTimer()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var inventory = Member().WithResource(Resource);
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, time);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var notifier = Notifier(factory);
        var before = notifier.SubscriberCount;
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        var whileOpen = notifier.SubscriberCount;
        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));

        await page.DisposeAsync();
        var readsWhenClosed = inventory.Reads;
        notifier.PublishRunEnded();
        time.Advance(TimeSpan.FromMinutes(5));

        Assert.AreEqual(before + 1, whileOpen, "The open page listens for run ends.");
        Assert.AreEqual(before, notifier.SubscriberCount);
        Assert.AreEqual(readsWhenClosed, inventory.Reads, "A closed page neither reloads nor checks.");
    }

    private static InventoryRunNotifier Notifier(WebHostFactory factory) => factory.Services.GetRequiredService<InventoryRunNotifier>();

    private static PaginationState Pagination(Inventory page) =>
        (PaginationState)typeof(Inventory).GetField("pagination", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;

    // The Scan now button's handler, then the render a click's event callback does; HtmlRenderer has no events to click it with.
    private static async Task PressScanNowAsync(Inventory page)
    {
        await (Task)typeof(Inventory).GetMethod("ScanNowAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null)!;
        typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null);
    }

    // What the notifier calls on the job's thread.
    private static void HearRunEnd(Inventory page, long runEnd) =>
        typeof(Inventory).GetMethod("OnRunEnded", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, [runEnd]);

    private static InventoryScan Completed(string at)
    {
        var time = DateTimeOffset.Parse(at, CultureInfo.InvariantCulture);
        var scan = InventoryScan.Start(InMemoryInventory.Subscription, InMemoryInventory.DefaultGroup, time);
        scan.Complete(1, 0, time);
        return scan;
    }

    // One 30-second check: whether it read anything, and the page it left.
    private static async Task<(bool Read, string Html)> CheckAsync(RenderedPage page, FakeTimeProvider time, InMemoryInventory inventory)
    {
        var readsBefore = inventory.Reads;
        time.Advance(CheckInterval);
        await page.SettleAsync();
        return (inventory.Reads > readsBefore, WebUtility.HtmlDecode(await page.HtmlAsync()));
    }

    // Each run gets the next id as it is added, as the IDENTITY column would.
    private static InventoryRun Run(bool finished)
    {
        var startedAt = DateTimeOffset.Parse("2026-12-05T09:59:00Z", CultureInfo.InvariantCulture);
        var run = InventoryRun.Start(Guid.NewGuid(), startedAt);
        if (finished)
        {
            run.Finish(run.Version, startedAt.AddMinutes(5));
        }

        return run;
    }

    private static InventoryScan Scan(string resourceGroup, string at, int runId, bool completed = true)
    {
        var time = DateTimeOffset.Parse(at, CultureInfo.InvariantCulture);
        var scan = InventoryScan.Start(InMemoryInventory.Subscription, resourceGroup, time, runId);
        if (completed)
        {
            scan.Complete(1, 0, time);
        }

        return scan;
    }

    // The signed-in test user is a member of the project that maps the groups, so every role sees them.
    private static InMemoryInventory Member(params string[] resourceGroups) =>
        new InMemoryInventory().WithProject("platform", resourceGroups.Length == 0 ? [InMemoryInventory.DefaultGroup] : resourceGroups, Guid.Parse(LocalEntra.DefaultObjectId));

    private static WebHostFactory CreateFactory(LocalEntra entra, InMemoryInventory inventory, TimeProvider? time = null) =>
        new(localEntra: entra, timeProvider: time, configureServices: inventory.ReplaceRepositories);
}
