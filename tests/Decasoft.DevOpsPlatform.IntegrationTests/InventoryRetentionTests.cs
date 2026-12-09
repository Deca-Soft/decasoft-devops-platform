using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: retention deletes across every group, so no other test's records may share it.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class InventoryRetentionTests
{
    private static readonly Guid Subscription = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly TimeSpan Keep = TimeSpan.FromDays(30);
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly Trigger _trigger = new();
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
        services.AddSingleton<TimeProvider>(_time);
        services.AddPersistence($"{server};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.AddScoped<ICurrentUser, Admin>();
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
    public async Task RetentionDeletesOnlyRecordsAndRunsNoReadUsesAndThePageReadsTheSame()
    {
        var at = (int days) => Now.AddDays(-days);
        var emptyRun = await SeedRunAsync(at(100), finished: true);
        var legacyA = await SeedAsync(Completed("rg-a", at(120)));
        var legacyE = await SeedAsync(Failed("rg-e", at(120)));
        var olderRemovalRun = await SeedAsync(InventoryScan.RecordRemoval(Subscription, "rg-g", 2, at(120)));

        var run1 = await SeedRunAsync(at(90), finished: true);
        var a1 = await SeedAsync(Completed("rg-a", at(90), run1));
        var b1 = await SeedAsync(Completed("rg-b", at(90), run1));
        var removalAnchor = await SeedAsync(InventoryScan.RecordRemoval(Subscription, "rg-c", 5, at(90), run1));
        var e1 = await SeedAsync(Failed("rg-e", at(90), run1));

        var run2 = await SeedRunAsync(at(60), finished: true);
        var a2 = await SeedAsync(Completed("rg-a", at(60), run2));
        var b2 = await SeedAsync(Failed("rg-b", at(60), run2));
        var c2 = await SeedAsync(Completed("rg-c", at(60), run2));

        var latestFinished = await SeedRunAsync(at(40), finished: true);
        var a3 = await SeedAsync(Completed("rg-a", at(40), latestFinished));
        var b3 = await SeedAsync(Failed("rg-b", at(40), latestFinished));
        var c3 = await SeedAsync(Completed("rg-c", at(40), latestFinished));

        var abandoned = await SeedRunAsync(at(35), finished: false);
        var a4 = await SeedAsync(InventoryScan.Start(Subscription, "rg-a", at(35), abandoned));
        var d1 = await SeedAsync(Completed("rg-d", at(10)));
        var d2 = await SeedAsync(Completed("rg-d", at(9)));
        await SeedItemAsync("rg-b", lastScanId: b1);
        _trigger.Configure("rg-a", "rg-b", "rg-c", "rg-d", "rg-e", "rg-g", "rg-z");
        var before = await ReadPageAsync();

        var result = await InScopeAsync<InventoryRetention, InventoryRetentionResult>(r => r.DeleteExpiredAsync(Keep, TestContext.CancellationToken));

        var after = await ReadPageAsync();
        Assert.AreEqual(new InventoryRetentionResult(ScansDeleted: 6, RunsDeleted: 2), result);
        CollectionAssert.AreEqual(
            new[] { olderRemovalRun, b1, removalAnchor, e1, a3, b3, c3, a4, d1, d2 },
            await ScanIdsAsync(),
            $"Deleted only {legacyA}, {legacyE}, {a1}, {a2}, {b2} and {c2}: older than 30 days, not a group's newest, not of the latest finished run or later, no row's last scan, not the newest removal that deleted rows.");
        CollectionAssert.AreEqual(new[] { run1, latestFinished, abandoned }, await RunIdsAsync(), $"Runs {emptyRun} and {run2} finished long ago and no record names them.");
        Assert.AreEqual(before, after, "Every line the page shows reads the same after retention.");
    }

    [TestMethod]
    public async Task ASecondPassDeletesNothingAndANewScanStillGetsAHigherId()
    {
        await SeedAsync(Completed("rg-a", Now.AddDays(-60)));
        await SeedAsync(Completed("rg-a", Now.AddDays(-50)));
        var newest = await SeedAsync(Completed("rg-a", Now.AddDays(-40)));

        var first = await InScopeAsync<InventoryRetention, InventoryRetentionResult>(r => r.DeleteExpiredAsync(Keep, TestContext.CancellationToken));
        var second = await InScopeAsync<InventoryRetention, InventoryRetentionResult>(r => r.DeleteExpiredAsync(Keep, TestContext.CancellationToken));
        var next = await InScopeAsync<InventorySync, int>(s => s.StartAsync(ResourceGroupScope.Create(Subscription, "rg-a"), TestContext.CancellationToken));

        Assert.AreEqual(new InventoryRetentionResult(2, 0), first);
        Assert.AreEqual(new InventoryRetentionResult(0, 0), second);
        Assert.AreEqual(newest + 1, next, "DELETE keeps the IDENTITY counter, so scan ids keep going up (docs/17).");
    }

    [TestMethod]
    public async Task TheNewestScanStaysWhenARemovalSupersededIt()
    {
        await SeedAsync(Completed("rg-h", Now.AddDays(-40)));
        await SeedAsync(InventoryScan.RecordRemoval(Subscription, "rg-h", 0, Now.AddDays(-40).AddHours(1)));
        var latestBefore = await ReadAsync(q => q.GetLatestScanAsync(TestContext.CancellationToken));

        var result = await InScopeAsync<InventoryRetention, InventoryRetentionResult>(r => r.DeleteExpiredAsync(Keep, TestContext.CancellationToken));

        Assert.AreEqual(new InventoryRetentionResult(0, 0), result);
        Assert.AreEqual(latestBefore, await ReadAsync(q => q.GetLatestScanAsync(TestContext.CancellationToken)), "The header's last scan line reads it.");
    }

    [TestMethod]
    public async Task OneBatchDeletesAtMostItsCountLowestIdsFirst()
    {
        var ids = new List<int>();
        for (var day = 60; day > 54; day--)
        {
            ids.Add(await SeedAsync(Completed("rg-a", Now.AddDays(-day))));
        }

        var deleted = await InScopeAsync<IInventoryScanRepository, int>(r => r.DeleteExpiredAsync(Now - Keep, latestFinishedRunId: null, maxCount: 2, TestContext.CancellationToken));

        Assert.AreEqual(2, deleted);
        CollectionAssert.AreEqual(ids.Skip(2).ToArray(), await ScanIdsAsync());
    }

    [TestMethod]
    public async Task WithoutAFinishedRunEveryRecordOfARunStays()
    {
        var unfinished = await SeedRunAsync(Now.AddDays(-90), finished: false);
        await SeedAsync(Completed("rg-a", Now.AddDays(-90), unfinished));
        await SeedAsync(Completed("rg-a", Now.AddDays(-89), unfinished));

        var result = await InScopeAsync<InventoryRetention, InventoryRetentionResult>(r => r.DeleteExpiredAsync(Keep, TestContext.CancellationToken));

        Assert.AreEqual(new InventoryRetentionResult(0, 0), result);
        Assert.HasCount(2, await ScanIdsAsync());
    }

    private async Task<string> ReadPageAsync()
    {
        var latest = await ReadAsync(q => q.GetLatestScanAsync(TestContext.CancellationToken));
        var failed = await ReadAsync(q => q.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken));
        var removal = await ReadAsync(q => q.ListLatestRemovalRunAsync(TestContext.CancellationToken));
        var notCompleted = await InScopeAsync<IInventoryScanRepository, IReadOnlyList<InventoryScanDto>>(
            r => r.ListLatestNotCompletedPerGroupAsync(0, InventoryProjections.Scan, TestContext.CancellationToken));
        await using var scope = _services!.CreateAsyncScope();
        var unscanned = await scope.ServiceProvider.GetRequiredService<InventoryScanRequests>().ListUnscannedGroupsAsync(TestContext.CancellationToken);
        return string.Join(
            Environment.NewLine,
            [$"latest: {latest}", .. failed.Select(s => $"failed: {s}"), .. removal.Select(s => $"removal: {s}"),
                .. notCompleted.Select(s => $"not completed: {s}"), .. unscanned.Groups.Select(g => $"unscanned: {g.ResourceGroup} {g.LatestScan}")]);
    }

    private static InventoryScan Completed(string group, DateTimeOffset at, int? inventoryRunId = null)
    {
        var scan = inventoryRunId is { } runId ? InventoryScan.Start(Subscription, group, at, runId) : InventoryScan.Start(Subscription, group, at);
        scan.Complete(1, 0, at);
        return scan;
    }

    private static InventoryScan Failed(string group, DateTimeOffset at, int? inventoryRunId = null)
    {
        var scan = inventoryRunId is { } runId ? InventoryScan.Start(Subscription, group, at, runId) : InventoryScan.Start(Subscription, group, at);
        scan.Fail(0, InventoryScan.ScanErrorCode, at);
        return scan;
    }

    private async Task<int> SeedAsync(InventoryScan scan)
    {
        await using var scope = _services!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        db.Set<InventoryScan>().Add(scan);
        await db.SaveChangesAsync(TestContext.CancellationToken);
        return scan.Id;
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

    private async Task SeedItemAsync(string group, int lastScanId)
    {
        await using var scope = _services!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        db.Set<InventoryItem>().Add(InventoryItem.Create(
            $"/subscriptions/{Subscription}/resourceGroups/{group}/providers/Microsoft.Storage/storageAccounts/kept", Subscription, group,
            "kept", "Microsoft.Storage/storageAccounts", "westeurope", "{}", lastScanId, Now.AddDays(-90)));
        await db.SaveChangesAsync(TestContext.CancellationToken);
    }

    private async Task<int[]> ScanIdsAsync()
    {
        await using var scope = _services!.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<InventoryScan>().OrderBy(s => s.Id).Select(s => s.Id).ToArrayAsync(TestContext.CancellationToken);
    }

    private async Task<int[]> RunIdsAsync()
    {
        await using var scope = _services!.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<InventoryRun>().OrderBy(r => r.Id).Select(r => r.Id).ToArrayAsync(TestContext.CancellationToken);
    }

    private async Task<TResult> ReadAsync<TResult>(Func<InventoryQueries, Task<TResult>> read)
    {
        await using var scope = _services!.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<InventoryQueries>());
    }

    private async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private sealed class Admin : ICurrentUser
    {
        public int UserId => throw new InvalidOperationException("Inventory reads need no user id.");

        public Guid ObjectId => throw new InvalidOperationException("Inventory reads need no object id.");

        public IReadOnlyList<string> Roles => [AppRoles.Admin];
    }

    private sealed class Trigger : IInventorySyncTrigger
    {
        public IReadOnlyList<ResourceGroupScope> ConfiguredGroups { get; private set; } = [];

        public void Configure(params string[] resourceGroups) =>
            ConfiguredGroups = [.. resourceGroups.Select(g => ResourceGroupScope.Create(Subscription, g))];

        public void RequestScan() => throw new NotSupportedException();
    }
}
