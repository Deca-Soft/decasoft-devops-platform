using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: each one empties InventoryScans, which a shared database's other tests still read.
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
public sealed class ScanIdentityTests
{
    private static readonly ResourceGroupScope Group = ResourceGroupScope.Create(Guid.Parse("55555555-5555-5555-5555-555555555555"), "rg-identity");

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
        services.AddScoped<ICurrentUser, NoUser>();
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
    public async Task AfterTheScansAreTruncatedTheNextScanIsRefusedAndDeletesNothing()
    {
        await ScanAsync(["web-a", "web-b"]);
        await ScanAsync(["web-a", "web-b"]);
        await SqlAsync("TRUNCATE TABLE [InventoryScans]");

        var (_, refusal) = await StartCheckedAsync();

        Assert.AreEqual(InventoryScan.ScanIdNotNewerCode, refusal?.Code);
        Assert.AreEqual("web-a,web-b", await NamesAsync());
        var refused = await SingleScanAsync();
        Assert.AreEqual($"{InventoryScanStatus.Failed}|{InventoryScan.ScanIdNotNewerCode}", $"{refused.Status}|{refused.FailureCode}", "Never left Running.");
    }

    [TestMethod]
    public async Task AfterTheScansAreReseededTheNextScanIsRefusedEvenWithTheSameId()
    {
        await ScanAsync(["web-a", "web-b"]);
        await SqlAsync("DELETE FROM [InventoryScans]");
        await SqlAsync("DBCC CHECKIDENT ('InventoryScans', RESEED, 0)");

        var (_, refusal) = await StartCheckedAsync();

        Assert.AreEqual(InventoryScan.ScanIdNotNewerCode, refusal?.Code);
        Assert.AreEqual("web-a,web-b", await NamesAsync());
    }

    [TestMethod]
    public async Task AfterAReseedBelowANewerScanOfTheGroupTheNextScanIsRefused()
    {
        var ct = TestContext.CancellationToken;
        await ScanAsync(["web-a"]);
        await SqlAsync("DBCC CHECKIDENT ('InventoryScans', RESEED, 1000)");
        var (failed, _) = await StartCheckedAsync();
        Assert.AreEqual(1001, failed);
        await InScopeAsync<InventorySync>(s => s.FailAsync(1001, 0, InventoryScan.ScanErrorCode, ct));
        await SqlAsync("DBCC CHECKIDENT ('InventoryScans', RESEED, 1)");

        var (_, refusal) = await StartCheckedAsync();

        Assert.AreEqual(InventoryScan.ScanIdNotNewerCode, refusal?.Code, "Scan 2 would leave scan 1001's failure as the group's newest record.");
    }

    [TestMethod]
    public async Task AfterTheScansAreDeletedTheNextScanStillDeletesWhatItDidNotSee()
    {
        await ScanAsync(["web-a", "web-b"]);
        await ScanAsync(["web-a", "web-b"]);
        await SqlAsync("DELETE FROM [InventoryScans]");

        var removed = await ScanAsync(["web-a"]);

        Assert.AreEqual(1, removed, "DELETE keeps the IDENTITY counter, so the new scan's id is still the newest.");
        Assert.AreEqual("web-a", await NamesAsync());
    }

    private async Task<int> ScanAsync(IReadOnlyList<string> names)
    {
        var ct = TestContext.CancellationToken;
        var (scan, refusal) = await StartCheckedAsync();
        Assert.IsNull(refusal);
        IReadOnlyList<InventoryResource> batch = [.. names.Select(n => new InventoryResource(
            $"/subscriptions/{Group.SubscriptionId}/resourceGroups/{Group.ResourceGroupName}/providers/Microsoft.Web/sites/{n}",
            n, "Microsoft.Web/sites", "westeurope", new Dictionary<string, string>()))];
        await InScopeAsync<InventorySync, InventoryBatchResult>(s => s.ApplyBatchAsync(scan, Group, batch, ct));
        return await InScopeAsync<InventorySync, int>(s => s.CompleteAsync(scan, Group, names.Count, ct));
    }

    // As InventorySyncCoordinator does: each step in its own scope, and a refusal marks the scan failed.
    private async Task<(int ScanId, DomainException? Refusal)> StartCheckedAsync()
    {
        var ct = TestContext.CancellationToken;
        var scan = await InScopeAsync<InventorySync, int>(s => s.StartAsync(Group, ct));
        try
        {
            await InScopeAsync<InventorySync>(s => s.EnsureNewestAsync(scan, Group, ct));
            return (scan, null);
        }
        catch (DomainException refusal)
        {
            await InScopeAsync<InventorySync>(s => s.FailAsync(scan, 0, refusal.Code, ct));
            return (scan, refusal);
        }
    }

    private async Task InScopeAsync<TService>(Func<TService, Task> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private async Task SqlAsync(string sql)
    {
        await using var scope = _services!.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.ExecuteSqlRawAsync(sql, TestContext.CancellationToken);
    }

    private async Task<string> NamesAsync()
    {
        await using var scope = _services!.CreateAsyncScope();
        var names = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<InventoryItem>()
            .OrderBy(i => i.Name).ThenBy(i => i.Id)
            .Select(i => i.Name)
            .ToListAsync(TestContext.CancellationToken);
        return string.Join(',', names);
    }

    private async Task<(InventoryScanStatus Status, string? FailureCode)> SingleScanAsync()
    {
        await using var scope = _services!.CreateAsyncScope();
        var scans = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<InventoryScan>()
            .Select(s => new { s.Status, s.FailureCode })
            .ToListAsync(TestContext.CancellationToken);
        var scan = Assert.ContainsSingle(scans);
        return (scan.Status, scan.FailureCode);
    }

    private async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    // The scans are the job's, with no user.
    private sealed class NoUser : ICurrentUser
    {
        public int UserId => throw NoUserError();

        public Guid ObjectId => throw NoUserError();

        public IReadOnlyList<string> Roles => throw NoUserError();

        private static InvalidOperationException NoUserError() => new("The inventory sync must not need a signed-in user.");
    }
}
