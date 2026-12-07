using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.QuickGrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// The inventory page in a circuit of the real host, told by the host's notifier when a sync run ends. The tests publish
// from their own thread, as the job does from its loop.
[TestClass]
public sealed partial class InventoryRunEndPageTests
{
    private const string Resource = "app-visible-only-with-access";
    private const string Scanning = "Scanning… the list updates when it finishes.";
    private const string TakingLonger = "The scan is taking longer than usual. Press Refresh to check again.";
    private const string CouldNotRun = "The scan couldn't run now because another instance is scanning. Press Scan now again later.";
    private const string StatusNotLoaded = "The scan status couldn't be loaded.";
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

        Publish(factory, InventoryRunEndKind.Ran);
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

        Publish(factory, InventoryRunEndKind.Ran);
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
        Publish(factory, InventoryRunEndKind.Ran);
        await page.SettleAsync();
        var readsAfterTheReload = inventory.Reads;
        var latest = factory.Services.GetRequiredService<IInventoryRunEvents>().LatestRunEnd;

        HearRunEnd(inventoryPage, new InventoryRunEnded(latest, InventoryRunEndKind.Ran));
        HearRunEnd(inventoryPage, new InventoryRunEnded(latest - 1, InventoryRunEndKind.Ran));
        await page.SettleAsync();

        Assert.AreEqual(readsAfterTheReload, inventory.Reads);
    }

    // A run that started before the click ends first: its push must not end the wait for the run the click asked for.
    [TestMethod]
    public async Task ARunEndFromARunStartedBeforeScanNowReloadsButKeepsWaitingAndTheRequestedRunsEndEndsTheWait()
    {
        var inventory = Member().WithResource(Resource)
            .WithRun(Run(finished: false))
            .WithScan(Scan(InMemoryInventory.DefaultGroup, "2026-12-05T10:00:00Z", runId: 1));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, new FakeTimeProvider(DateTimeOffset.UtcNow));
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));

        inventory.WithResource("app-from-the-earlier-run");
        Publish(factory, InventoryRunEndKind.Ran);
        await page.SettleAsync();
        var afterTheEarlierRun = WebUtility.HtmlDecode(await page.HtmlAsync());
        inventory.WithRun(Run(finished: true)).WithScan(Scan(InMemoryInventory.DefaultGroup, "2026-12-05T16:01:00Z", runId: 2));
        Publish(factory, InventoryRunEndKind.Ran);
        await page.SettleAsync();
        var afterTheRequestedRun = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(Scanning, afterTheEarlierRun, "The earlier run has no record after the click: the page keeps waiting.");
        Assert.Contains("app-from-the-earlier-run", afterTheEarlierRun, "The earlier run's end still reloads the data.");
        Assert.IsTrue(ScanNowDisabled(afterTheEarlierRun), "Scan now stays disabled while the requested scan is pending.");
        Assert.DoesNotContain(Scanning, afterTheRequestedRun);
        Assert.Contains(NewScanLine, afterTheRequestedRun);
        Assert.IsFalse(ScanNowDisabled(afterTheRequestedRun));
    }

    // Another process held the lease, the request's retry found it held too, and the job gave the scan up.
    [TestMethod]
    public async Task WhenTheJobGivesUpTheRequestedScanThePageSaysSoOffersScanNowAgainAndChecksNoMore()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var inventory = Member().WithResource(Resource)
            .WithRun(Run(finished: true))
            .WithScan(Scan(InMemoryInventory.DefaultGroup, "2026-12-05T10:00:00Z", runId: 1));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, time);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));

        Publish(factory, InventoryRunEndKind.CouldNotRun);
        await page.SettleAsync();
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());
        var after = await CheckAsync(page, time, inventory);

        Assert.Contains(CouldNotRun, html);
        Assert.DoesNotContain(Scanning, html);
        Assert.IsFalse(ScanNowDisabled(html), "The user can ask again.");
        Assert.IsFalse(after.Read, "The wait ended: nothing is checked.");
    }

    // The scan given up here was run by another process anyway: the page has what it waited for.
    [TestMethod]
    public async Task AGivenUpScanWhoseGroupsFinishedInALaterRunElsewhereEndsTheWaitAsFinished()
    {
        var inventory = Member().WithResource(Resource)
            .WithRun(Run(finished: true))
            .WithScan(Scan(InMemoryInventory.DefaultGroup, "2026-12-05T10:00:00Z", runId: 1));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, new FakeTimeProvider(DateTimeOffset.UtcNow));
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));
        inventory.WithRun(Run(finished: true)).WithScan(Scan(InMemoryInventory.DefaultGroup, "2026-12-05T16:01:00Z", runId: 2));

        Publish(factory, InventoryRunEndKind.CouldNotRun);
        await page.SettleAsync();
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.DoesNotContain(CouldNotRun, html);
        Assert.DoesNotContain(Scanning, html);
        Assert.Contains(NewScanLine, html);
    }

    // The reload a run end started reads the status before the click and finishes after it: "Scanning…" must stay.
    [TestMethod]
    public async Task AReloadAlreadyUnderWayWhenScanNowIsPressedLeavesScanningOnScreen()
    {
        var inventory = Member().WithResource(Resource).WithScan(Completed("2026-12-05T10:00:00Z"));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, new FakeTimeProvider(DateTimeOffset.UtcNow));
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        var reloadWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        inventory.DuringNextTypeList = async () =>
        {
            reloadWaiting.SetResult();
            await release.Task;
        };
        Publish(factory, InventoryRunEndKind.Ran);
        await reloadWaiting.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
        var gridReadsBefore = inventory.PageRequests.Count;

        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));
        release.SetResult();
        await EventuallyAsync(() => inventory.PageRequests.Count > gridReadsBefore);
        await page.SettleAsync();
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(Scanning, html);
        Assert.IsTrue(ScanNowDisabled(html));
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

    // A group whose scan failed in the requested run has finished: waiting on it would only run out the three minutes.
    [TestMethod]
    public async Task AGroupWhoseScanFailedInTheRequestedRunCountsAsFinished()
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
        var failed = Scan("rg-two", "2026-12-05T16:01:00Z", runId: 2, completed: false);
        failed.Fail(0, InventoryScan.ScanErrorCode, DateTimeOffset.Parse("2026-12-05T16:01:00Z", CultureInfo.InvariantCulture));
        inventory.WithRun(Run(finished: true))
            .WithScan(Scan(InMemoryInventory.DefaultGroup, "2026-12-05T16:00:00Z", runId: 2))
            .WithScan(failed);

        var check = await CheckAsync(page, time, inventory);
        var afterTheReload = await CheckAsync(page, time, inventory);

        Assert.IsTrue(check.Read);
        Assert.DoesNotContain(Scanning, check.Html);
        Assert.IsFalse(afterTheReload.Read, "The wait ended with the reload.");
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

    // Checks that could not read say nothing about the scan's speed.
    [TestMethod]
    public async Task AfterThreeMinutesOfChecksThatCouldNotReadThePageSaysTheStatusCouldNotBeLoaded()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var inventory = Member().WithResource(Resource)
            .WithRun(Run(finished: true))
            .WithScan(Scan(InMemoryInventory.DefaultGroup, "2026-12-05T10:00:00Z", runId: 1));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, time);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));
        inventory.LatestRunIdFailure = new TimeoutException("The database did not answer.");

        (bool Read, string Html) last = (false, string.Empty);
        for (var check = 0; check < 6; check++)
        {
            last = await CheckAsync(page, time, inventory);
        }

        Assert.Contains(StatusNotLoaded, last.Html);
        Assert.DoesNotContain(TakingLonger, last.Html);
        Assert.DoesNotContain(Scanning, last.Html);
    }

    [TestMethod]
    public async Task ARefusedCheckBlocksThePageAndChecksNoMore()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var inventory = Member().WithResource(Resource).WithRun(Run(finished: true));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, time);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));
        inventory.LatestRunIdFailure = Forbidden();

        var refused = await CheckAsync(page, time, inventory);
        var readsAfterTheRefusal = inventory.Reads;
        time.Advance(TimeSpan.FromMinutes(5));
        await page.SettleAsync();

        Assert.Contains(DomainErrorTranslator.Forbidden.Text, refused.Html);
        Assert.DoesNotContain(Resource, refused.Html, "Nothing read before the refusal stays on screen.");
        Assert.AreEqual(readsAfterTheRefusal, inventory.Reads);
    }

    // Refused elsewhere on the page (here the grid) while a scan is pending: the blocked page must not keep reading.
    [TestMethod]
    public async Task APageBlockedWhileAScanIsPendingChecksNoMore()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var inventory = Member().WithResource(Resource).WithRun(Run(finished: true));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, time);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));
        inventory.ListFailure = Forbidden();

        await page.InvokeAsync(() => (Task)typeof(Inventory).GetMethod("ShowHiddenChangedAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(inventoryPage, null)!);
        await page.SettleAsync();
        var blocked = WebUtility.HtmlDecode(await page.HtmlAsync());
        var readsWhenBlocked = inventory.Reads;
        for (var check = 0; check < 10; check++)
        {
            time.Advance(CheckInterval);
            await page.SettleAsync();
        }

        Assert.Contains(DomainErrorTranslator.Forbidden.Text, blocked, "Arranged: the grid's refusal blocked the page.");
        Assert.AreEqual(readsWhenBlocked, inventory.Reads);
    }

    // The baseline only lets the fallback tell a later run from an earlier one; without it Scan now still asks, and the push
    // still ends the wait.
    [TestMethod]
    public async Task WhenTheBaselineCantBeReadScanNowStillAsksStartsNoChecksAndARunEndEndsTheWait()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var log = new LogRecorder();
        var inventory = Member().WithResource(Resource).WithRun(Run(finished: true));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, time, services => services.AddSingleton<ILoggerProvider>(log));
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        inventory.LatestRunIdFailure = new TimeoutException("The database did not answer.");

        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));
        var pending = WebUtility.HtmlDecode(await page.HtmlAsync());
        inventory.LatestRunIdFailure = null;
        var readsWhilePending = inventory.Reads;
        for (var check = 0; check < 10; check++)
        {
            time.Advance(CheckInterval);
            await page.SettleAsync();
        }

        var readsAfterTenIntervals = inventory.Reads;
        Publish(factory, InventoryRunEndKind.Ran);
        await page.SettleAsync();
        var afterTheRunEnd = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(Scanning, pending, "The request was sent.");
        Assert.DoesNotContain("The scan couldn't be requested", pending);
        Assert.AreEqual(readsWhilePending, readsAfterTenIntervals, "No baseline, so no fallback checks.");
        Assert.DoesNotContain(Scanning, afterTheRunEnd);
        var warning = Assert.ContainsSingle(log.WarningsFromTheApp);
        Assert.AreEqual("InventoryScanBaselineFailed", warning.EventName);
        Assert.Contains("ErrorType=TimeoutException", warning.Values);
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

    // The notifier is a Singleton holding each open page's handler: a page that didn't let go would leak its circuit, and
    // an undisposed timer would keep the page reachable from the timer queue.
    [TestMethod]
    public async Task AClosedPageLetsGoOfTheNotifierAndItsCheckTimer()
    {
        var time = new TimerCountingTimeProvider(new FakeTimeProvider(DateTimeOffset.UtcNow));
        var inventory = Member().WithResource(Resource);
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory, time);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var notifier = factory.Services.GetRequiredService<InventoryRunNotifier>();
        var before = notifier.SubscriberCount;
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        var whileOpen = notifier.SubscriberCount;
        var timersBeforeTheClick = time.Created;
        await page.InvokeAsync(() => PressScanNowAsync(inventoryPage));
        var checkTimers = time.CreatedSince(timersBeforeTheClick);

        await page.SettleAsync();
        await page.DisposeAsync();
        var readsWhenClosed = inventory.Reads;
        Publish(factory, InventoryRunEndKind.Ran);
        time.Fake.Advance(TimeSpan.FromMinutes(5));
        await page.SettleAsync();

        Assert.AreEqual(before + 1, whileOpen, "The open page listens for run ends.");
        Assert.AreEqual(before, notifier.SubscriberCount);
        Assert.IsNotEmpty(checkTimers, "Arranged: Scan now started the check timer.");
        Assert.IsTrue(checkTimers.All(timer => timer.Disposed), "Every check timer the page started is disposed once it closes.");
        Assert.AreEqual(readsWhenClosed, inventory.Reads, "A closed page neither reloads nor checks.");
    }

    [TestMethod]
    public async Task TheHostGivesPagesARunEndReaderThatIsNotThePublisherAndTheJobsRunEndsReachIt()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, Member());
        var events = factory.Services.GetRequiredService<IInventoryRunEvents>();
        var heard = new List<InventoryRunEnded>();
        using var subscription = events.Subscribe(heard.Add);

        Publish(factory, InventoryRunEndKind.CouldNotRun);

        Assert.IsNotInstanceOfType<IInventoryRunPublisher>(events);
        Assert.IsNotInstanceOfType<InventoryRunNotifier>(events);
        Assert.AreSame(factory.Services.GetRequiredService<InventoryRunNotifier>(), factory.Services.GetRequiredService<IInventoryRunPublisher>());
        Assert.AreEqual(InventoryRunEndKind.CouldNotRun, Assert.ContainsSingle(heard).Kind);
    }

    private static void Publish(WebHostFactory factory, InventoryRunEndKind kind) =>
        factory.Services.GetRequiredService<IInventoryRunPublisher>().PublishRunEnded(kind);

    private static PaginationState Pagination(Inventory page) =>
        (PaginationState)typeof(Inventory).GetField("pagination", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;

    // The Scan now button's handler, then the render a click's event callback does; HtmlRenderer has no events to click it with.
    private static async Task PressScanNowAsync(Inventory page)
    {
        await (Task)typeof(Inventory).GetMethod("ScanNowAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null)!;
        typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null);
    }

    // What the notifier calls on the job's thread.
    private static void HearRunEnd(Inventory page, InventoryRunEnded runEnd) =>
        typeof(Inventory).GetMethod("OnRunEnded", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, [runEnd]);

    private static bool ScanNowDisabled(string html)
    {
        var button = ScanNowButton().Match(html);
        Assert.IsTrue(button.Success, "The page shows no Scan now button.");
        return button.Value.Contains("aria-disabled=\"true\"", StringComparison.Ordinal);
    }

    [GeneratedRegex("<fluent-button[^>]*data-testid=\"inventory-scan-now\"[^>]*>")]
    private static partial Regex ScanNowButton();

    private static DomainException Forbidden() => new("auth.forbidden", DomainErrorKind.Forbidden, "Not allowed.");

    // For work that finishes off the dispatcher, after a gate the test opened.
    private async Task EventuallyAsync(Func<bool> condition)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        patience.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), patience.Token);
        }
    }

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

    private static WebHostFactory CreateFactory(LocalEntra entra, InMemoryInventory inventory, TimeProvider? time = null, Action<IServiceCollection>? more = null) =>
        new(localEntra: entra, timeProvider: time, configureServices: services =>
        {
            inventory.ReplaceRepositories(services);
            more?.Invoke(services);
        });

    // The fake clock, with every timer it hands out remembered, so a test can see which were disposed.
    private sealed class TimerCountingTimeProvider(FakeTimeProvider fake) : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<CountedTimer> _timers = [];

        public FakeTimeProvider Fake { get; } = fake;

        public int Created
        {
            get
            {
                lock (_lock)
                {
                    return _timers.Count;
                }
            }
        }

        public IReadOnlyList<CountedTimer> CreatedSince(int count)
        {
            lock (_lock)
            {
                return [.. _timers.Skip(count)];
            }
        }

        public override DateTimeOffset GetUtcNow() => Fake.GetUtcNow();

        public override TimeZoneInfo LocalTimeZone => Fake.LocalTimeZone;

        public override long TimestampFrequency => Fake.TimestampFrequency;

        public override long GetTimestamp() => Fake.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new CountedTimer(Fake.CreateTimer(callback, state, dueTime, period));
            lock (_lock)
            {
                _timers.Add(timer);
            }

            return timer;
        }
    }

    private sealed class CountedTimer(ITimer inner) : ITimer
    {
        private int _disposed;

        public bool Disposed => Volatile.Read(ref _disposed) == 1;

        public bool Change(TimeSpan dueTime, TimeSpan period) => inner.Change(dueTime, period);

        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
            inner.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _disposed, 1);
            return inner.DisposeAsync();
        }
    }
}
