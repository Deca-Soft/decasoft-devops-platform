using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: each one fills the type list's cap with types of its own.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class HiddenTypeListTests
{
    private static readonly ResourceGroupScope Group = ResourceGroupScope.Create(Guid.Parse("66666666-6666-6666-6666-666666666666"), "rg-type-list");

    private ServiceProvider? _services;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public async Task CreateDatabaseAsync()
    {
        if (Environment.GetEnvironmentVariable("DEVOPSAPP_SQL_TESTS") != "1")
        {
            Assert.Inconclusive("SQL integration tests are off. Set DEVOPSAPP_SQL_TESTS=1 to run them locally.");
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddTestStepUpEvidence();
        services.AddPersistence($"{TestSqlServer.ConnectionString};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.AddScoped<AdminUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<AdminUser>());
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
    public async Task HiddenTypesSortingFirstNeverPushAVisibleTypePastTheCap()
    {
        // Every hidden type sorts before the visible "zz" ones; half of them in upper case, as another API could return them.
        var hidden = ResourceTypes.HiddenTypes.Select((type, n) => n % 2 == 0 ? type : type.ToUpperInvariant()).ToList();
        var visible = (List<string>)["Microsoft.Sql/servers/databases", .. Enumerable.Range(0, InventoryItem.TypesMaxCount - 1).Select(n => $"Zz.T{n:D3}/things")];
        await SeedAsync([.. hidden, .. visible]);

        var shown = await ListTypesAsync(includeHidden: false);
        var withHidden = await ListTypesAsync(includeHidden: true);

        Assert.AreEqual(string.Join(", ", visible), string.Join(", ", shown), ignoreCase: true, "Every visible type, in type order, and no hidden one.");
        Assert.HasCount(InventoryItem.TypesMaxCount, withHidden);
        Assert.AreEqual(string.Join(", ", ResourceTypes.HiddenTypes), string.Join(", ", withHidden.Take(ResourceTypes.HiddenTypes.Count)), ignoreCase: true,
            "Shown, the hidden types come back, ahead of the visible ones by type order.");
    }

    private async Task SeedAsync(IReadOnlyList<string> types)
    {
        await using var scope = _services!.CreateAsyncScope();
        var sync = scope.ServiceProvider.GetRequiredService<InventorySync>();
        var scan = await sync.StartAsync(Group, TestContext.CancellationToken);
        await sync.ApplyBatchAsync(scan, Group, [.. types.Select((type, n) => new InventoryResource(
            $"/subscriptions/{Group.SubscriptionId}/resourceGroups/{Group.ResourceGroupName}/providers/{type}/r-{n}",
            $"r-{n}", type, "westeurope", new Dictionary<string, string>()))], TestContext.CancellationToken);
    }

    private async Task<IReadOnlyList<string>> ListTypesAsync(bool includeHidden)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<AdminUser>().SignIn();
        return await scope.ServiceProvider.GetRequiredService<InventoryQueries>().ListTypesAsync(includeHidden, TestContext.CancellationToken);
    }

    /// <summary>The sync reads no user; the type list is read as an Admin, who sees every group.</summary>
    private sealed class AdminUser : ICurrentUser
    {
        private string[]? _roles;

        public int UserId => throw NoUser();

        public Guid ObjectId => throw NoUser();

        public IReadOnlyList<string> Roles => _roles ?? throw NoUser();

        public void SignIn() => _roles = [AppRoles.Admin];

        private static InvalidOperationException NoUser() => new("The inventory sync must not need a signed-in user.");
    }
}
