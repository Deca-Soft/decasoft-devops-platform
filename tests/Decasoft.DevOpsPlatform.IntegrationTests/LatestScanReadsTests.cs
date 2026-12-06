using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: each one fills the cap with groups of its own.
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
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

        var server = Environment.GetEnvironmentVariable("DEVOPSAPP_TEST_SQL")
            ?? @"Server=.\LOCALHOST;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True";

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddPersistence($"{server};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.AddScoped<ScopeUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ScopeUser>());
        services.AddSingleton<IInventorySyncTrigger>(_trigger);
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

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, await ReadAsync(q => q.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken)), isConfigured: true);

        Assert.StartsWith("The last scan of rg-zz-failed failed at", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public async Task MoreFailedGroupsThanTheCapSayThatTheListIsCut()
    {
        await SeedAsync([.. Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount + 1).Select(n => Failed($"rg-{n:D4}"))]);

        var failed = await ReadAsync(q => q.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken));
        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, failed, isConfigured: true);

        Assert.HasCount(InventoryScan.LatestPerGroupMaxCount + 1, lines);
        Assert.StartsWith("The last scan of rg-0099 failed at", lines[^2]);
        Assert.AreEqual("Only the first 100 failed resource groups are listed; more have failed.", lines[^1]);
    }

    [TestMethod]
    public async Task AsManyFailedGroupsAsTheCapAreAllListedWithoutACutLine()
    {
        await SeedAsync([.. Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount).Select(n => Failed($"rg-{n:D4}"))]);

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, await ReadAsync(q => q.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken)), isConfigured: true);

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
        var line = InventoryViewModelMapper.DescribeLatestRemoval(run, isConfigured: true);

        Assert.AreEqual("rg-zz-removed", Assert.ContainsSingle(run).ResourceGroup, "Not the earlier run, nor an empty removal, nor a group scanned again since.");
        Assert.AreEqual("Removed 3 resources of rg-zz-removed at Dec 5, 09:00 UTC (no longer configured in Inventory:ResourceGroups).", line);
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
        Assert.IsNull(InventoryViewModelMapper.DescribeLatestRemoval(run, isConfigured: true));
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
    public async Task EveryConfiguredGroupTheLatestRunMissedShowsItsLine()
    {
        var other = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var secondRun = Start.AddHours(6);
        foreach (var group in new[] { "rg-a", "rg-b", "rg-c", "rg-x" })
        {
            await SeedAsync([Completed(group, Start)]);
        }

        await SeedAsync([Completed("rg-b", Start, other)]);
        await SeedAsync([InventoryScan.Start(Subscription, "rg-a", secondRun)]);
        await SeedAsync([Completed("rg-c", secondRun)]);
        _trigger.Configure(Subscription, "rg-a", "rg-b", "rg-c", "rg-d");

        var lines = await DescribeOtherGroupsAsync();

        Assert.HasCount(3, lines, "rg-x and rg-b of the other subscription aren't configured; rg-c was scanned.");
        Assert.AreEqual("rg-a couldn't be scanned: its scan started at Dec 5, 14:00 UTC never finished; the list shows its data from then or earlier.", lines[0]);
        Assert.AreEqual("rg-b couldn't be scanned in the latest run; the list shows its data from Dec 5, 08:00 UTC.", lines[1]);
        Assert.AreEqual("rg-d couldn't be scanned yet; the list has no data for it.", lines[2]);
    }

    [TestMethod]
    public async Task AScanRunningInTheCurrentRunAndTheGroupsItHasNotReachedShowNoLine()
    {
        await SeedAsync([Completed("rg-a", Start)]);
        await SeedAsync([Completed("rg-b", Start)]);
        await SeedAsync([InventoryScan.Start(Subscription, "rg-a", Start.AddHours(6))]);
        _trigger.Configure(Subscription, "rg-a", "rg-b", "rg-new");

        var lines = await DescribeOtherGroupsAsync();
        var scanLine = InventoryViewModelMapper.DescribeScan(await ReadAsync(q => q.GetLatestScanAsync(TestContext.CancellationToken)), isConfigured: true);

        Assert.IsEmpty(lines);
        Assert.AreEqual("Scanning rg-a since Dec 5, 14:00 UTC…", scanLine);
    }

    [TestMethod]
    public async Task MoreConfiguredGroupsThanTheCapSayTheCheckDoesNotCoverThemAll()
    {
        var groups = Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount + 1).Select(n => $"rg-{n:D4}").ToArray();
        await SeedAsync([.. groups.Select(g => Completed(g, Start))]);
        _trigger.Configure(Subscription, groups);

        var lines = await DescribeOtherGroupsAsync();

        Assert.AreEqual(
            "More resource groups are configured than this check covers (100); some that couldn't be scanned may not be listed.",
            Assert.ContainsSingle(lines));
    }

    private async Task<IReadOnlyList<string>> DescribeOtherGroupsAsync()
    {
        var latest = await ReadAsync(q => q.GetLatestScanAsync(TestContext.CancellationToken));
        var failed = await ReadAsync(q => q.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken));
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignInAsViewer();
        var unscanned = await scope.ServiceProvider.GetRequiredService<InventoryScanRequests>().ListUnscannedGroupsAsync(TestContext.CancellationToken);
        return InventoryViewModelMapper.DescribeOtherFailedGroups(latest, failed, unscanned, isConfigured: true);
    }

    // Exactly the cap of groups whose latest scan completed, all sorting before "rg-zz".
    private static IEnumerable<InventoryScan> CompletedGroups() => Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount).Select(n =>
    {
        var scan = InventoryScan.Start(Subscription, $"rg-{n:D4}", Start);
        scan.Complete(0, 0, Start);
        return scan;
    });

    private static InventoryScan Completed(string group, DateTimeOffset at, Guid? subscriptionId = null)
    {
        var scan = InventoryScan.Start(subscriptionId ?? Subscription, group, at);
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
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignInAsViewer();
        return await read(scope.ServiceProvider.GetRequiredService<InventoryQueries>());
    }

    private async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    // The removal is the job's, with no user; the reads are a page's, so they run as a Viewer.
    private sealed class ScopeUser : ICurrentUser
    {
        private string[]? _roles;

        public int UserId => throw NoUser();

        public Guid ObjectId => throw NoUser();

        public IReadOnlyList<string> Roles => _roles ?? throw NoUser();

        public void SignInAsViewer() => _roles = [AppRoles.Viewer];

        private static InvalidOperationException NoUser() => new("The inventory sync must not need a signed-in user.");
    }

    private sealed class ConfiguredTrigger : IInventorySyncTrigger
    {
        public IReadOnlyList<ResourceGroupScope> ConfiguredGroups { get; private set; } = [];

        public bool IsConfigured => ConfiguredGroups.Count > 0;

        public void Configure(Guid subscriptionId, params string[] resourceGroups) =>
            ConfiguredGroups = [.. resourceGroups.Select(g => ResourceGroupScope.Create(subscriptionId, g))];

        public void RequestScan() => throw new NotSupportedException();
    }
}
