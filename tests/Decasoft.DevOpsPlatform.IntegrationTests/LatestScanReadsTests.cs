using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: each one fills the cap with groups of its own.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class LatestScanReadsTests
{
    private static readonly Guid Subscription = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset Start = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);

    private readonly ConfiguredTrigger _trigger = new();
    private ServiceProvider? _services;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public async Task CreateDatabaseAsync()
    {
        if (Environment.GetEnvironmentVariable("DEVOPSAPP_SQL_TESTS") != "1")
        {
            Assert.Inconclusive("SQL integration tests are off. Set DEVOPSAPP_SQL_TESTS=1 to run them locally.");
        }

        var server = TestSqlServer.ConnectionString;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddTestStepUpEvidence();
        services.AddPersistence($"{server};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.AddScoped<ScopeUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ScopeUser>());
        services.AddSingleton<IInventorySyncTrigger>(_trigger);
        services.AddScoped(_ => new InventoryConfiguredGroups(_trigger.ConfiguredGroups));
        // These tests only read: the Entra check before a write is not reached.
        services.AddSingleton<IEntraDirectory>(new Decasoft.DevOpsPlatform.WebTests.EntitledEntraDirectory());
        services.AddSingleton(new EntraCheckSettings(Application: null));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync(TestContext.CancellationToken);
    }

    [TestCleanup]
    public async Task DropDatabaseAsync()
    {
        if (_services is null)
        {
            return;
        }

        await using (var scope = _services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.EnsureDeletedAsync();
        }

        await _services.DisposeAsync();
    }

    [TestMethod]
    public async Task AFailedGroupSortingAfterTheCapStillShowsItsLine()
    {
        await SeedAsync([.. CompletedGroups(), Failed("rg-zz-failed")]);

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, await ReadAsync(q => q.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken)), isConfigured: true, timeZoneId: null);

        Assert.StartsWith("The last scan of rg-zz-failed failed at", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public async Task MoreFailedGroupsThanTheCapSayThatTheListIsCut()
    {
        await SeedAsync([.. Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount + 1).Select(n => Failed($"rg-{n:D4}"))]);

        var failed = await ReadAsync(q => q.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken));
        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, failed, isConfigured: true, timeZoneId: null);

        Assert.HasCount(InventoryScan.LatestPerGroupMaxCount + 1, lines);
        Assert.StartsWith("The last scan of rg-0099 failed at", lines[^2]);
        Assert.AreEqual("Only the first 100 failed resource groups are listed; more have failed.", lines[^1]);
    }

    [TestMethod]
    public async Task AsManyFailedGroupsAsTheCapAreAllListedWithoutACutLine()
    {
        await SeedAsync([.. Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount).Select(n => Failed($"rg-{n:D4}"))]);

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, await ReadAsync(q => q.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken)), isConfigured: true, timeZoneId: null);

        Assert.HasCount(InventoryScan.LatestPerGroupMaxCount, lines);
        Assert.StartsWith("The last scan of rg-0099 failed at", lines[^1]);
    }

    [TestMethod]
    public async Task ARemovalOfAGroupSortingAfterTheCapStillShowsTheRemovalLine()
    {
        var removedThenScannedAgain = InventoryScan.Start(Subscription, "rg-zz-back", Start.AddHours(2));
        removedThenScannedAgain.Complete(1, 0, Start.AddHours(2));
        await SeedAsync([.. CompletedGroups(), InventoryScan.RecordRemoval(Subscription, "rg-zz-earlier", 9, Start)]);
        await SeedAsync(
        [
            InventoryScan.RecordRemoval(Subscription, "rg-zz-back", 4, Start.AddHours(1)),
            InventoryScan.RecordRemoval(Subscription, "rg-zz-empty", 0, Start.AddHours(1)),
            InventoryScan.RecordRemoval(Subscription, "rg-zz-removed", 3, Start.AddHours(1)),
        ]);
        await SeedAsync([removedThenScannedAgain]);

        var run = await ReadAsync(q => q.ListLatestRemovalRunAsync(TestContext.CancellationToken));
        var line = InventoryViewModelMapper.DescribeLatestRemoval(run, isConfigured: true, timeZoneId: null)?.Plain;

        Assert.AreEqual("rg-zz-removed", Assert.ContainsSingle(run).ResourceGroup, "Not the earlier run, nor an empty removal, nor a group scanned again since.");
        Assert.AreEqual("Removed 3 resources of rg-zz-removed at Dec 5, 09:00 UTC (no longer a project environment or in Inventory:ResourceGroups).", line);
    }

    [TestMethod]
    public async Task AnOlderRemovalRunDoesNotComeBackWhenEveryGroupOfTheLatestRunIsScannedAgain()
    {
        var latestRun = Start.AddHours(1);
        await SeedAsync([InventoryScan.RecordRemoval(Subscription, "rg-older", 9, Start)]);
        await SeedAsync(
        [
            InventoryScan.RecordRemoval(Subscription, "rg-back-a", 4, latestRun),
            InventoryScan.RecordRemoval(Subscription, "rg-back-b", 2, latestRun),
        ]);
        await SeedAsync([Completed("rg-back-a", Start.AddHours(2)), Completed("rg-back-b", Start.AddHours(2))]);

        var run = await ReadAsync(q => q.ListLatestRemovalRunAsync(TestContext.CancellationToken));

        Assert.IsEmpty(run, "rg-older was removed by an earlier run; showing it as the latest would date it wrongly.");
        Assert.IsNull(InventoryViewModelMapper.DescribeLatestRemoval(run, isConfigured: true, timeZoneId: null));
    }

    [TestMethod]
    public async Task TheNewestRemovalByIdIsTheLatestRunEvenWhenTheClockWentBack()
    {
        await SeedAsync([InventoryScan.RecordRemoval(Subscription, "rg-a", 4, Start.AddHours(2))]);
        await SeedAsync([Completed("rg-a", Start.AddHours(3))]);
        await SeedAsync([InventoryScan.RecordRemoval(Subscription, "rg-b", 2, Start.AddHours(1))]);

        var run = await ReadAsync(q => q.ListLatestRemovalRunAsync(TestContext.CancellationToken));

        Assert.AreEqual("rg-b", Assert.ContainsSingle(run).ResourceGroup, "rg-b's removal is the newest record; an earlier clock must not hide it.");
    }

    [TestMethod]
    public async Task AnUnconfiguredFailedGroupSortingAfterTheCapGetsItsRemovalRecord()
    {
        await SeedAsync([.. CompletedGroups(), Failed("rg-zz-failed")]);

        var removals = await InScopeAsync<InventorySync, IReadOnlyList<UnconfiguredGroupRemoval>>(
            s => s.RemoveUnconfiguredGroupsAsync([ResourceGroupScope.Create(Subscription, "rg-0000")], TestContext.CancellationToken));

        Assert.AreEqual("rg-zz-failed:0", string.Join(';', removals.Select(r => $"{r.ResourceGroup}:{r.ItemsRemoved}")));
    }

    [TestMethod]
    public async Task AnUnconfiguredGroupAfterAsManyFailedConfiguredGroupsAsTheCapGetsItsRemovalRecord()
    {
        var configuredGroups = Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount).Select(n => $"rg-{n:D4}").ToList();
        await SeedAsync([.. configuredGroups.Select(Failed), Failed("rg-zz-gone")]);

        var removals = await InScopeAsync<InventorySync, IReadOnlyList<UnconfiguredGroupRemoval>>(
            s => s.RemoveUnconfiguredGroupsAsync([.. configuredGroups.Select(g => ResourceGroupScope.Create(Subscription, g))], TestContext.CancellationToken));

        Assert.AreEqual("rg-zz-gone:0", string.Join(';', removals.Select(r => $"{r.ResourceGroup}:{r.ItemsRemoved}")));
    }

    [TestMethod]
    public async Task EveryConfiguredGroupTheLatestFinishedRunMissedShowsItsLine()
    {
        var other = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var secondRun = Start.AddHours(6);
        var first = await SeedRunAsync(Start, finished: true);
        foreach (var group in new[] { "rg-a", "rg-b", "rg-c", "rg-x" })
        {
            await SeedAsync([Completed(group, Start, inventoryRunId: first)]);
        }

        await SeedAsync([Completed("rg-b", Start, first, other)]);
        var second = await SeedRunAsync(secondRun, finished: true);
        await SeedAsync([InventoryScan.Start(Subscription, "rg-a", secondRun, second)]);
        await SeedAsync([Completed("rg-c", secondRun, second)]);
        _trigger.Configure(Subscription, "rg-a", "rg-b", "rg-c", "rg-d");

        var lines = await DescribeOtherGroupsAsync();

        Assert.HasCount(3, lines, "rg-x and rg-b of the other subscription aren't configured; rg-c was scanned.");
        Assert.AreEqual("rg-a couldn't be scanned: its scan started at Dec 5, 14:00 UTC never finished; the list shows its data from then or earlier.", lines[0]);
        Assert.AreEqual("rg-b couldn't be scanned in the latest run; the list shows its data from Dec 5, 08:00 UTC.", lines[1]);
        Assert.AreEqual("rg-d hasn't been scanned yet; the list has no data for it.", lines[2]);
    }

    [TestMethod]
    public async Task AScanRunningInTheCurrentRunAndTheGroupsItHasNotReachedShowNoLine()
    {
        var first = await SeedRunAsync(Start, finished: true);
        await SeedAsync([Completed("rg-a", Start, first)]);
        await SeedAsync([Completed("rg-b", Start, first)]);
        var current = await SeedRunAsync(Start.AddHours(6), finished: false);
        await SeedAsync([InventoryScan.Start(Subscription, "rg-a", Start.AddHours(6), current)]);
        _trigger.Configure(Subscription, "rg-a", "rg-b");

        var lines = await DescribeOtherGroupsAsync();
        var scanLine = InventoryViewModelMapper.DescribeScan(await ReadAsync(q => q.GetLatestScanAsync(TestContext.CancellationToken)), isConfigured: true, timeZoneId: null).Plain;

        Assert.IsEmpty(lines);
        Assert.AreEqual("Scanning rg-a since Dec 5, 14:00 UTC…", scanLine);
    }

    [TestMethod]
    public async Task AGroupRemovedAndConfiguredAgainThatTheLatestRunMissedHasNoData()
    {
        var first = await SeedRunAsync(Start, finished: true);
        await SeedAsync([Completed("rg-a", Start, first), Completed("rg-b", Start, first)]);
        var second = await SeedRunAsync(Start.AddHours(6), finished: true);
        await SeedAsync([Completed("rg-a", Start.AddHours(6), second)]);
        await SeedAsync([InventoryScan.RecordRemoval(Subscription, "rg-b", 1, Start.AddHours(6), second)]);
        var third = await SeedRunAsync(Start.AddHours(12), finished: true);
        await SeedAsync([Completed("rg-a", Start.AddHours(12), third)]);
        _trigger.Configure(Subscription, "rg-a", "rg-b");

        var lines = await DescribeOtherGroupsAsync();

        Assert.AreEqual("rg-b hasn't been scanned yet; the list has no data for it.", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public async Task AsManyConfiguredGroupsAsTheCapWithTheirNamesInAnotherSubscriptionAreAllChecked()
    {
        var other = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var groups = Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount - 1).Select(n => $"rg-{n:D4}").ToArray();
        var first = await SeedRunAsync(Start, finished: true);
        await SeedAsync([.. groups.Select(g => Completed(g, Start, first, other))]);
        var second = await SeedRunAsync(Start.AddHours(6), finished: true);
        await SeedAsync([.. groups.Skip(1).Select(g => Completed(g, Start.AddHours(6), second)), Completed("rg-zzzz", Start.AddHours(6), second, other)]);
        _trigger.Configure([.. groups.Select(g => ResourceGroupScope.Create(Subscription, g)), ResourceGroupScope.Create(other, "rg-zzzz")]);

        var lines = await DescribeOtherGroupsAsync();

        Assert.AreEqual(
            "rg-0000 hasn't been scanned yet; the list has no data for it.",
            Assert.ContainsSingle(lines),
            "Only the configured subscription's scans count, and 100 configured groups need no cut line.");
    }

    [TestMethod]
    public async Task MoreConfiguredGroupsThanTheCapSaySoOnce()
    {
        var groups = Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount + 1).Select(n => $"rg-{n:D4}").ToArray();
        var first = await SeedRunAsync(Start, finished: true);
        await SeedAsync([.. groups.Select(g => Completed(g, Start, first))]);
        _trigger.Configure(Subscription, groups);

        var lines = await DescribeOtherGroupsAsync();

        Assert.AreEqual(
            "Only the first 100 inventoried resource groups are checked for a scan the latest run missed.",
            Assert.ContainsSingle(lines));
    }

    // What the Inventory page waits on after Scan now: the newest run, finished or not, and each group's newest record, its
    // group matched by key whatever the case of the stored name.
    [TestMethod]
    public async Task ScanProgressGivesTheNewestRunIdAndEachConfiguredGroupsNewestRecordWithItsRunAndState()
    {
        var ct = TestContext.CancellationToken;
        var secondStart = Start.AddHours(6);
        var first = await SeedRunAsync(Start, finished: true);
        await SeedAsync([Completed("rg-a", Start, first), Completed("rg-b", Start, first), Completed("RG-C", Start, first)]);
        var second = await SeedRunAsync(secondStart, finished: false);
        var failed = InventoryScan.Start(Subscription, "rg-b", secondStart, second);
        failed.Fail(0, InventoryScan.ScanErrorCode, secondStart);
        await SeedAsync([InventoryScan.Start(Subscription, "rg-a", secondStart, second)]);
        await SeedAsync([failed]);
        _trigger.Configure(Subscription, "rg-a", "rg-b", "rg-c", "rg-d");

        var progress = await ScanRequestsAsync(s => s.GetScanProgressAsync(ct));
        var latestRunId = await ScanRequestsAsync(s => s.GetLatestRunIdAsync(ct));

        Assert.AreEqual(second, progress.LatestRunId, "The newest run counts while it still runs.");
        Assert.AreEqual(second, latestRunId);
        CollectionAssert.AreEqual(
            new[]
            {
                $"rg-a|{second}|{secondStart:O}|Running",
                $"rg-b|{second}|{secondStart:O}|Failed",
                $"rg-c|{first}|{Start:O}|Completed",
                "rg-d|||",
            },
            progress.Groups.Select(g => $"{g.ResourceGroup}|{g.InventoryRunId}|{g.StartedAtUtc:O}|{g.Status}").ToArray());
        Assert.IsFalse(progress.MoreThanChecked);
    }

    [TestMethod]
    public async Task BeforeTheFirstRunTheLatestRunIdIsZero()
    {
        var latestRunId = await ScanRequestsAsync(s => s.GetLatestRunIdAsync(TestContext.CancellationToken));

        Assert.AreEqual(0, latestRunId);
    }

    [TestMethod]
    public async Task StartingARunAgainWithItsKeyWritesNoSecondRunAndFinishingItAgainChangesNothing()
    {
        var ct = TestContext.CancellationToken;
        var key = Guid.NewGuid();

        var started = await InScopeAsync<InventoryRuns, InventoryRunStarted>(r => r.StartAsync(key, ct));
        var again = await InScopeAsync<InventoryRuns, InventoryRunStarted>(r => r.StartAsync(key, ct));
        await InScopeAsync<InventoryRuns, bool>(async r => { await r.FinishAsync(started.InventoryRunId, started.Version, ct); return true; });
        await InScopeAsync<InventoryRuns, bool>(async r => { await r.FinishAsync(started.InventoryRunId, started.Version, ct); return true; });

        await using var scope = _services!.CreateAsyncScope();
        var run = Assert.ContainsSingle(await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<InventoryRun>().ToListAsync(ct));
        Assert.AreEqual(started, again);
        Assert.IsNotNull(run.FinishedAtUtc);
        Assert.AreEqual(1, run.Version);
    }

    [TestMethod]
    public async Task AStaleVersionDoesNotFinishARun()
    {
        var ct = TestContext.CancellationToken;
        var started = await InScopeAsync<InventoryRuns, InventoryRunStarted>(r => r.StartAsync(Guid.NewGuid(), ct));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            InScopeAsync<InventoryRuns, bool>(async r => { await r.FinishAsync(started.InventoryRunId, started.Version + 1, ct); return true; }));

        Assert.AreEqual(InventoryRun.VersionConflictCode, error.Code);
        Assert.IsNull(await InScopeAsync<IInventoryRunRepository, int?>(r => r.GetLatestFinishedAsync(run => (int?)run.Id, ct)));
    }

    private async Task<int> SeedRunAsync(DateTimeOffset startedAt, bool finished)
    {
        var run = InventoryRun.Start(Guid.NewGuid(), startedAt);
        if (finished)
        {
            run.Finish(run.Version, startedAt.AddMinutes(5));
        }

        await using var scope = _services!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        db.Set<InventoryRun>().Add(run);
        await db.SaveChangesAsync(TestContext.CancellationToken);
        return run.Id;
    }

    private async Task<IReadOnlyList<string>> DescribeOtherGroupsAsync()
    {
        var latest = await ReadAsync(q => q.GetLatestScanAsync(TestContext.CancellationToken));
        var failed = await ReadAsync(q => q.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken));
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignInAsAdmin();
        var unscanned = await scope.ServiceProvider.GetRequiredService<InventoryScanRequests>().ListUnscannedGroupsAsync(TestContext.CancellationToken);
        return InventoryViewModelMapper.DescribeOtherFailedGroups(latest, failed, unscanned, isConfigured: true, timeZoneId: null);
    }

    // Exactly the cap of groups whose latest scan completed, all sorting before "rg-zz".
    private static IEnumerable<InventoryScan> CompletedGroups() => Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount).Select(n =>
    {
        var scan = InventoryScan.Start(Subscription, $"rg-{n:D4}", Start);
        scan.Complete(0, 0, Start);
        return scan;
    });

    private static InventoryScan Completed(string group, DateTimeOffset at, int? inventoryRunId = null, Guid? subscriptionId = null)
    {
        var scan = inventoryRunId is { } runId
            ? InventoryScan.Start(subscriptionId ?? Subscription, group, at, runId)
            : InventoryScan.Start(subscriptionId ?? Subscription, group, at);
        scan.Complete(1, 0, at);
        return scan;
    }

    private static InventoryScan Failed(string group)
    {
        var scan = InventoryScan.Start(Subscription, group, Start);
        scan.Fail(0, InventoryScan.ScanErrorCode, Start);
        return scan;
    }

    private async Task SeedAsync(IReadOnlyList<InventoryScan> scans)
    {
        await using var scope = _services!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        db.Set<InventoryScan>().AddRange(scans);
        await db.SaveChangesAsync(TestContext.CancellationToken);
    }

    private async Task<TResult> ReadAsync<TResult>(Func<InventoryQueries, Task<TResult>> read)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignInAsAdmin();
        return await read(scope.ServiceProvider.GetRequiredService<InventoryQueries>());
    }

    private async Task<TResult> ScanRequestsAsync<TResult>(Func<InventoryScanRequests, Task<TResult>> read)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignInAsAdmin();
        return await read(scope.ServiceProvider.GetRequiredService<InventoryScanRequests>());
    }

    private async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    // The removal is the job's, with no user; the reads are a page's, so they run as an Admin, who sees the whole inventory.
    private sealed class ScopeUser : ICurrentUser
    {
        private string[]? _roles;

        public int UserId => throw NoUser();

        public Guid ObjectId => throw NoUser();

        public IReadOnlyList<string> Roles => _roles ?? throw NoUser();

        public void SignInAsAdmin() => _roles = [AppRoles.Admin];

        private static InvalidOperationException NoUser() => new("The inventory sync must not need a signed-in user.");
    }

    private sealed class ConfiguredTrigger : IInventorySyncTrigger
    {
        public IReadOnlyList<ResourceGroupScope> ConfiguredGroups { get; private set; } = [];

        public void Configure(Guid subscriptionId, params string[] resourceGroups) =>
            Configure([.. resourceGroups.Select(g => ResourceGroupScope.Create(subscriptionId, g))]);

        public void Configure(IReadOnlyList<ResourceGroupScope> groups) => ConfiguredGroups = groups;

        public void RequestScan() => throw new NotSupportedException();
    }
}
