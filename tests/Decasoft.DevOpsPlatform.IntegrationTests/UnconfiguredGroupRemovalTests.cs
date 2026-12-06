using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: the removal looks at the whole inventory, so rows of other tests would change its outcome.
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
public sealed class UnconfiguredGroupRemovalTests
{
    private static readonly Guid Subscription = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly ResourceGroupScope GroupA = ResourceGroupScope.Create(Subscription, "rg-a");
    private static readonly ResourceGroupScope GroupB = ResourceGroupScope.Create(Subscription, "rg-b");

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
    public async Task AGroupRemovedFromTheConfigurationLosesItsRowsAndItsFailedScanAndAKeepsEverything()
    {
        var ct = TestContext.CancellationToken;
        await ScanAsync(GroupA, ["web-a", "db-a"]);
        await ScanAsync(GroupB, ["web-b", "db-b"]);
        var failed = await InScopeAsync<InventorySync, int>(s => s.StartAsync(GroupB, ct));
        await InScopeAsync<InventorySync>(s => s.FailAsync(failed, 0, InventoryScan.ScanErrorCode, ct));
        Assert.AreEqual(InventoryScanStatus.Failed, (await LatestOfAsync("rg-b")).Status, "Arranged: rg-b's last scan failed.");
        var rowsOfA = await RowsAsync("rg-a");

        var removals = await InScopeAsync<InventorySync, IReadOnlyList<UnconfiguredGroupRemoval>>(s => s.RemoveUnconfiguredGroupsAsync([GroupA], ct));

        Assert.AreEqual("rg-b:2", string.Join(';', removals.Select(r => $"{r.ResourceGroup}:{r.ItemsRemoved}")));
        Assert.AreEqual(0, await CountAsync("rg-b"));
        Assert.AreEqual(rowsOfA, await RowsAsync("rg-a"), "rg-a is untouched.");
        var latestOfB = await LatestOfAsync("rg-b");
        Assert.AreEqual(InventoryScanStatus.Completed, latestOfB.Status, "rg-b no longer has a failed scan to show.");
        Assert.AreEqual(2, latestOfB.ItemsRemoved);
        Assert.AreEqual(InventoryScanKind.Removal, latestOfB.Kind);

        var again = await InScopeAsync<InventorySync, IReadOnlyList<UnconfiguredGroupRemoval>>(s => s.RemoveUnconfiguredGroupsAsync([GroupA], ct));

        Assert.IsEmpty(again, "Repeating it removes and records nothing.");
        Assert.AreEqual(rowsOfA, await RowsAsync("rg-a"));
        Assert.AreEqual(2, (await LatestOfAsync("rg-b")).ItemsRemoved, "A second record would be newer and show 0.");
    }

    [TestMethod]
    public async Task TheLatestScanIsTheLastReadOfAzureNotARemovalRecord()
    {
        var ct = TestContext.CancellationToken;
        await ScanAsync(GroupB, ["web-b"]);
        await ScanAsync(GroupA, ["web-a", "db-a"]);

        await InScopeAsync<InventorySync, IReadOnlyList<UnconfiguredGroupRemoval>>(s => s.RemoveUnconfiguredGroupsAsync([GroupA], ct));

        var latest = await ReadAsync(q => q.GetLatestScanAsync(ct));
        Assert.AreEqual("rg-a|Scan|2", $"{latest?.ResourceGroup}|{latest?.Kind}|{latest?.ItemsSeen}");
    }

    [TestMethod]
    public async Task RemovingMostOfALargeInventoryIsRefusedAndDeletesNothing()
    {
        var ct = TestContext.CancellationToken;
        await ScanAsync(GroupA, ["web-a"]);
        await ScanAsync(GroupB, [.. Enumerable.Range(0, InventoryScan.MinRowsForShareCheck).Select(n => $"web-b-{n}")]);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(
            () => InScopeAsync<InventorySync, IReadOnlyList<UnconfiguredGroupRemoval>>(s => s.RemoveUnconfiguredGroupsAsync([GroupA], ct)));

        Assert.AreEqual(InventoryScan.UnconfiguredRemovalRefusedCode, error.Code);
        Assert.AreEqual(InventoryScan.MinRowsForShareCheck, await CountAsync("rg-b"));
        Assert.AreEqual(InventoryScanStatus.Completed, (await LatestOfAsync("rg-b")).Status);
        Assert.AreEqual(0, (await LatestOfAsync("rg-b")).ItemsRemoved, "No removal record was written.");
    }

    [TestMethod]
    public async Task GroupCountsTranslateToSqlInGroupOrder()
    {
        var ct = TestContext.CancellationToken;
        await ScanAsync(GroupA, ["web-a", "db-a"]);
        await ScanAsync(GroupB, ["web-b"]);

        var counts = await InScopeAsync<IInventoryItemRepository, IReadOnlyList<InventoryGroupCount>>(r => r.CountPerGroupAsync(ct));

        Assert.AreEqual("rg-a:2;rg-b:1", string.Join(';', counts.Select(c => $"{c.ResourceGroup}:{c.Rows}")));
    }

    private async Task ScanAsync(ResourceGroupScope scope, IReadOnlyList<string> names)
    {
        var ct = TestContext.CancellationToken;
        var scan = await InScopeAsync<InventorySync, int>(s => s.StartAsync(scope, ct));
        IReadOnlyList<InventoryResource> batch = [.. names.Select(n => new InventoryResource(
            $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}/providers/Microsoft.Web/sites/{n}",
            n, "Microsoft.Web/sites", "westeurope", new Dictionary<string, string>()))];
        await InScopeAsync<InventorySync>(s => s.ApplyBatchAsync(scan, scope, batch, ct));
        await InScopeAsync<InventorySync, int>(s => s.CompleteAsync(scan, scope, names.Count, ct));
    }

    private async Task<string> RowsAsync(string group)
    {
        var rows = await ReadAsync(q => q.ListPageAsync(
            new InventoryItemFilter(group), new PageRequest<InventoryItemSort>(0, 50, InventoryItemSort.Name, false), TestContext.CancellationToken));
        return string.Join(',', rows.Select(r => $"{r.InventoryItemId}:{r.Name}"));
    }

    private Task<int> CountAsync(string group) => ReadAsync(q => q.CountAsync(new InventoryItemFilter(group), TestContext.CancellationToken));

    // Straight from the table: the page's reads return only failed scans or the latest removal run.
    private async Task<InventoryScanDto> LatestOfAsync(string group)
    {
        await using var scope = _services!.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<InventoryScan>()
            .Where(s => s.ResourceGroup == group)
            .OrderByDescending(s => s.Id)
            .Select(s => new InventoryScanDto(s.SubscriptionId, s.ResourceGroup, s.Status, s.StartedAtUtc, s.FinishedAtUtc, s.ItemsSeen, s.ItemsRemoved, s.FailureCode, s.Kind))
            .FirstAsync(TestContext.CancellationToken);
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

    private async Task InScopeAsync<TService>(Func<TService, Task> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    // The removal is the job's, with no user; the reads that check it are a page's, so they run as a Viewer.
    private sealed class ScopeUser : ICurrentUser
    {
        private string[]? _roles;

        public int UserId => throw NoUser();

        public Guid ObjectId => throw NoUser();

        public IReadOnlyList<string> Roles => _roles ?? throw NoUser();

        public void SignInAsViewer() => _roles = [AppRoles.Viewer];

        private static InvalidOperationException NoUser() => new("The inventory sync must not need a signed-in user.");
    }
}
