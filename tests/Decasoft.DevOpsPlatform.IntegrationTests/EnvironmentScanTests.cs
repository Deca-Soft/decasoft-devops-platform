using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// DOP-86 against SQL: environments added or removed on Projects change what the next run scans, in the same process.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class EnvironmentScanTests
{
    private static readonly Guid Subscription = Guid.Parse("99999999-0000-0000-0000-000000000086");
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);
    private static readonly JobLeaseTiming Timing = new(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));

    private readonly CountingTrigger _trigger = new();
    private readonly CountingReader _azure = new();
    private ServiceProvider? _services;
    private int _adminId;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public async Task CreateDatabaseAsync()
    {
        if (Environment.GetEnvironmentVariable(TestSqlServer.EnabledVariable) != "1")
        {
            Assert.Inconclusive("SQL integration tests are off. Set DEVOPSAPP_SQL_TESTS=1 to run them locally.");
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddPersistence($"{TestSqlServer.ConnectionString};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.AddScoped<ScopeUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ScopeUser>());
        // The Entra check is off, as in Development: these tests are about what the sync scans.
        services.AddSingleton<IEntraDirectory>(new Decasoft.DevOpsPlatform.WebTests.EntitledEntraDirectory());
        services.AddSingleton(new EntraCheckSettings(Application: null));
        services.AddSingleton(new InventoryConfiguredGroups([]));
        services.AddSingleton<IInventorySyncTrigger>(_trigger);
        services.AddSingleton<IInventoryReader>(_azure);
        services.AddSingleton<IBackgroundOperationRunner, ScopePerOperationRunner>();
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await using (var scope = _services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync(TestContext.CancellationToken);
        }

        _adminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), TestContext.CancellationToken));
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
    public async Task AnEnvironmentAddedAfterARunWithNothingToScanIsScannedByScanNowWithoutARestart()
    {
        _azure.Resources["rg-new"] = 2;
        var before = await RunAsync();
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "orders", "Orders"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 0, "Production", Subscription, "rg-new"), ct));

        await AsAdminAsync<InventoryScanRequests>((s, ct) => s.RequestScanAsync(ct));
        var after = await RunAsync();

        Assert.AreEqual(InventoryRunEnd.NothingToScan, before.End);
        Assert.AreEqual(1, _trigger.Requests);
        Assert.AreEqual(InventoryRunEnd.Ran, after.End);
        var scan = Assert.ContainsSingle(await ScansAsync());
        Assert.AreEqual("rg-new|Scan|Completed|2", $"{scan.ResourceGroup}|{scan.Kind}|{scan.Status}|{scan.ItemsSeen}");
        Assert.AreEqual(2, await RowsAsync("rg-new"));
    }

    [TestMethod]
    public async Task AGroupTwoProjectsMapInDifferentCaseIsScannedOnceAndShowsScannedOnBoth()
    {
        _azure.Resources["rg-shared"] = 1;
        _azure.Resources["RG-SHARED"] = 1;
        var payments = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var billing = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "billing", "Billing"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), payments, 0, "Production", Subscription, "rg-shared"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), billing, 0, "Production", Subscription, "RG-SHARED"), ct));
        var unscanned = await AdminAsync((s, ct) => s.ListAsync(ct));

        var result = await RunAsync();
        var scanned = await AdminAsync((s, ct) => s.ListAsync(ct));

        Assert.ContainsSingle(result.Outcomes);
        Assert.AreEqual(1, _azure.Reads, "One read of Azure for the shared group.");
        Assert.IsFalse(unscanned.Environments.Any(e => e.Scanned));
        Assert.IsTrue(scanned.Environments.All(e => e.Scanned));
        Assert.HasCount(2, scanned.Environments);
    }

    [TestMethod]
    public async Task AfterTheLastEnvironmentOfASmallGroupIsRemovedTheNextRunRemovesItsRowsAndRecordsTheRemoval()
    {
        _azure.Resources["rg-keep"] = 3;
        _azure.Resources["rg-small"] = 1;
        var small = await ArrangeTwoGroupsScannedAsync("rg-keep", "rg-small");

        await AdminAsync((s, ct) => s.RemoveEnvironmentAsync(new RemoveEnvironmentCommand(Guid.NewGuid(), small, 0), ct));
        var result = await RunAsync();

        Assert.AreEqual("rg-keep", Assert.ContainsSingle(result.Outcomes).Scope.ResourceGroupName);
        Assert.AreEqual(0, await RowsAsync("rg-small"));
        Assert.AreEqual(3, await RowsAsync("rg-keep"));
        var removal = (await ScansAsync()).Where(s => s.ResourceGroup == "rg-small").MaxBy(s => s.Id)!;
        Assert.AreEqual("Removal|Completed|1", $"{removal.Kind}|{removal.Status}|{removal.ItemsRemoved}");
        Assert.AreEqual(0, await CountAsync<InventoryRemovalRefusal>());
    }

    [TestMethod]
    public async Task AfterTheLastEnvironmentOfMostOfTheInventoryIsRemovedTheNextRunRecordsARefusalAndDeletesNothing()
    {
        _azure.Resources["rg-keep"] = 1;
        _azure.Resources["rg-big"] = InventoryScan.MinRowsForShareCheck;
        var big = await ArrangeTwoGroupsScannedAsync("rg-keep", "rg-big");

        await AdminAsync((s, ct) => s.RemoveEnvironmentAsync(new RemoveEnvironmentCommand(Guid.NewGuid(), big, 0), ct));
        await RunAsync();

        Assert.AreEqual(InventoryScan.MinRowsForShareCheck, await RowsAsync("rg-big"));
        Assert.IsFalse((await ScansAsync()).Any(s => s.Kind == InventoryScanKind.Removal));
        var refusal = await InScopeAsync<PlatformDbContext, InventoryRemovalRefusal>(db => db.Set<InventoryRemovalRefusal>().SingleAsync(TestContext.CancellationToken));
        Assert.AreEqual(
            $"{InventoryRemovalGuard.UnconfiguredGroups}|{InventoryRemovalRefusalStatus.Refused}|{InventoryScan.MinRowsForShareCheck}|{InventoryScan.MinRowsForShareCheck + 1}",
            $"{refusal.Guard}|{refusal.Status}|{refusal.Removing}|{refusal.Total}");
    }

    // Two projects, one group each, both scanned once; returns the environment id of the second group.
    private async Task<int> ArrangeTwoGroupsScannedAsync(string kept, string removed)
    {
        var keeper = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "keeper", "Keeper"), ct));
        var leaver = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "leaver", "Leaver"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), keeper, 0, "Production", Subscription, kept), ct));
        var environmentId = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), leaver, 0, "Production", Subscription, removed), ct));
        Assert.HasCount(2, (await RunAsync()).Outcomes, "Arranged: both groups scanned.");
        return environmentId;
    }

    private async Task<InventoryRunResult> RunAsync() =>
        await _services!.GetRequiredService<InventorySyncCoordinator>().RunAsync(Retention, Timing, TestContext.CancellationToken);

    private Task<List<InventoryScan>> ScansAsync() =>
        InScopeAsync<PlatformDbContext, List<InventoryScan>>(db => db.Set<InventoryScan>().OrderBy(s => s.Id).ToListAsync(TestContext.CancellationToken));

    private Task<int> RowsAsync(string resourceGroup) =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<InventoryItem>().CountAsync(i => i.ResourceGroup == resourceGroup, TestContext.CancellationToken));

    private Task<int> CountAsync<TEntity>()
        where TEntity : class =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<TEntity>().CountAsync(TestContext.CancellationToken));

    private Task AdminAsync(Func<ProjectAdministration, CancellationToken, Task> change) => AsAdminAsync(change);

    private async Task AsAdminAsync<TService>(Func<TService, CancellationToken, Task> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_adminId, AppRoles.Admin, Guid.NewGuid());
        await operation(scope.ServiceProvider.GetRequiredService<TService>(), TestContext.CancellationToken);
    }

    private async Task<TResult> AdminAsync<TResult>(Func<ProjectAdministration, CancellationToken, Task<TResult>> change)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_adminId, AppRoles.Admin, Guid.NewGuid());
        return await change(scope.ServiceProvider.GetRequiredService<ProjectAdministration>(), TestContext.CancellationToken);
    }

    private async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    // "Scan now" reaches the job through this; the test then runs the coordinator as the job does on a request.
    private sealed class CountingTrigger : IInventorySyncTrigger
    {
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        public void RequestScan() => Interlocked.Increment(ref _requests);
    }

    // Resources[group] sites per group, named after it; a group nobody listed reads as empty.
    private sealed class CountingReader : IInventoryReader
    {
        private int _reads;

        public Dictionary<string, int> Resources { get; } = new(StringComparer.Ordinal);

        public int Reads => Volatile.Read(ref _reads);

        public Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(scope);
            Interlocked.Increment(ref _reads);
            var count = Resources.TryGetValue(scope.ResourceGroupName, out var found) ? found : 0;
            IReadOnlyList<InventoryResource> sites = [.. Enumerable.Range(0, count).Select(n => new InventoryResource(
                $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}/providers/Microsoft.Web/sites/site-{n}",
                $"site-{n}",
                "Microsoft.Web/sites",
                "westeurope",
                new Dictionary<string, string>()))];
            return Task.FromResult(new InventoryPage(sites, ContinuationToken: null, TotalRecords: sites.Count));
        }
    }

    // The host's BackgroundOperationRunner is internal to the Web host: the same scope per step, written again here.
    private sealed class ScopePerOperationRunner(IServiceScopeFactory scopes) : IBackgroundOperationRunner
    {
        public async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
            where TService : notnull
        {
            await using var scope = scopes.CreateAsyncScope();
            return await operation(scope.ServiceProvider.GetRequiredService<TService>(), cancellationToken);
        }

        public async Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
            where TService : notnull
        {
            await using var scope = scopes.CreateAsyncScope();
            await operation(scope.ServiceProvider.GetRequiredService<TService>(), cancellationToken);
        }
    }

    // Registration runs with no user, as sign-in does; every other operation as the user signed in here. The sync never asks.
    private sealed class ScopeUser : ICurrentUser
    {
        private int? _userId;
        private string[]? _roles;
        private Guid? _objectId;

        public int UserId => _userId ?? throw NoUser();

        public Guid ObjectId => _objectId ?? throw NoUser();

        public IReadOnlyList<string> Roles => _roles ?? throw NoUser();

        public void SignIn(int userId, string role, Guid objectId)
        {
            _userId = userId;
            _roles = [role];
            _objectId = objectId;
        }

        private static InvalidOperationException NoUser() => new("No user is signed in to this scope.");
    }
}
