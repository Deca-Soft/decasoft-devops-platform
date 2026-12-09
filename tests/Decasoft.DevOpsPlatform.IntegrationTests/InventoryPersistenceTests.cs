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

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class InventoryPersistenceTests
{
    private static readonly ResourceGroupScope Scope = ResourceGroupScope.Create(Guid.Parse("22222222-2222-2222-2222-222222222222"), "rg-inventory");
    private static ServiceProvider? s_services;

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task CreateDatabaseAsync(TestContext context)
    {
        if (Environment.GetEnvironmentVariable("DEVOPSAPP_SQL_TESTS") != "1")
        {
            return;
        }

        var server = TestSqlServer.ConnectionString;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddTestStepUpEvidence();
        services.AddPersistence($"{server};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.AddScoped<ScopeUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ScopeUser>());
        s_services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await using var scope = s_services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync(context.CancellationToken);
    }

    [ClassCleanup]
    public static async Task DropDatabaseAsync()
    {
        if (s_services is null)
        {
            return;
        }

        await using (var scope = s_services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.EnsureDeletedAsync();
        }

        await s_services.DisposeAsync();
    }

    [TestMethod]
    public async Task TwoScansUpsertByResourceIdAndDeleteOnlyWhatTheSecondDidNotSee()
    {
        var services = RequireDatabase();
        var ct = TestContext.CancellationToken;

        var first = await StartAsync(services);
        await InScopeAsync<InventorySync>(services, s => s.ApplyBatchAsync(first, Scope, [Resource("web-a"), Resource("web-b"), Resource("Web-A")], ct));
        Assert.AreEqual(0, await InScopeAsync<InventorySync, int>(services, s => s.CompleteAsync(first, Scope, 2, ct)));

        var second = await StartAsync(services);
        var batch = await InScopeAsync<InventorySync, InventoryBatchResult>(services, s => s.ApplyBatchAsync(second, Scope, [Resource("WEB-A", location: "northeurope")], ct));
        var removed = await InScopeAsync<InventorySync, int>(services, s => s.CompleteAsync(second, Scope, 1, ct));

        Assert.AreEqual(new InventoryBatchResult(0, 1, 0), batch, "Found by hash although the case differs.");
        Assert.AreEqual(1, removed);
        // Filtered to this test's group: the tests share one database and may run in any order.
        var rows = await ListAsync(services, new InventoryItemFilter(Scope.ResourceGroupName), InventoryItemSort.Name);
        Assert.AreEqual("WEB-A|northeurope", string.Join(';', rows.Select(r => $"{r.Name}|{r.Location}")), "One row; the latest name and location win.");

        var latest = await ReadAsAdminAsync<InventoryScanDto?>(services, q => q.GetLatestScanAsync(ct));
        Assert.AreEqual(InventoryScanStatus.Completed, latest?.Status);
        Assert.AreEqual(1, latest?.ItemsRemoved);
    }

    [TestMethod]
    public async Task OverlappingScansNeverDeleteARowTheNewerScanSaw()
    {
        var services = RequireDatabase();
        var ct = TestContext.CancellationToken;
        var scope = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-inventory-overlap");

        var older = await StartAsync(services, scope);
        var newer = await StartAsync(services, scope);
        await InScopeAsync<InventorySync>(services, s => s.ApplyBatchAsync(newer, scope, [Resource("api", scope: scope)], ct));
        var afterNewer = Assert.ContainsSingle(await ListAsync(services, new InventoryItemFilter(scope.ResourceGroupName), InventoryItemSort.Name));
        var stale = Resource("api", scope: scope) with { Name = "api-old-name", Location = "northeurope" };
        await InScopeAsync<InventorySync>(services, s => s.ApplyBatchAsync(older, scope, [stale], ct));

        Assert.AreEqual(0, await InScopeAsync<InventorySync, int>(services, s => s.CompleteAsync(older, scope, 1, ct)), "The older scan's completion keeps the row.");
        Assert.AreEqual(0, await InScopeAsync<InventorySync, int>(services, s => s.CompleteAsync(newer, scope, 1, ct)), "The older scan did not take the row back.");
        var row = Assert.ContainsSingle(await ListAsync(services, new InventoryItemFilter(scope.ResourceGroupName), InventoryItemSort.Name));
        Assert.AreEqual("api", row.Name, "The newer scan's name wins.");
        Assert.AreEqual("westeurope", row.Location, "The newer scan's location wins.");
        Assert.AreEqual(afterNewer.LastSeenAtUtc, row.LastSeenAtUtc, "The older scan doesn't move the sighting.");
    }

    [TestMethod]
    public async Task PagesAreStableSortedAndFiltered()
    {
        var services = RequireDatabase();
        var ct = TestContext.CancellationToken;
        var scope = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-paging");

        var scan = await InScopeAsync<InventorySync, int>(services, s => s.StartAsync(scope, ct));
        await InScopeAsync<InventorySync>(services, s => s.ApplyBatchAsync(scan, scope,
            [Resource("b-db", "Microsoft.Sql/servers", scope), Resource("a-app", "Microsoft.Web/sites", scope),
             Resource("c-100%", "Microsoft.Web/sites", scope), Resource("d-vault", "Microsoft.KeyVault/vaults", scope)], ct));

        var byTypeDescending = await ListAsync(services, new InventoryItemFilter("rg-paging"), InventoryItemSort.Type, descending: true);
        Assert.AreEqual("Microsoft.Web/sites,Microsoft.Web/sites,Microsoft.Sql/servers,Microsoft.KeyVault/vaults", string.Join(',', byTypeDescending.Select(r => r.Type)));

        var secondPage = await ListAsync(services, new InventoryItemFilter("rg-paging"), InventoryItemSort.Name, startIndex: 2, count: 2);
        Assert.AreEqual("c-100%,d-vault", string.Join(',', secondPage.Select(r => r.Name)));

        // A % in the user's text is a literal, not a wildcard.
        var percent = await ListAsync(services, new InventoryItemFilter(NameContains: "100%"), InventoryItemSort.Name);
        Assert.AreEqual("c-100%", string.Join(',', percent.Select(r => r.Name)));

        var sites = await ReadAsAdminAsync<int>(services, q => q.CountAsync(new InventoryItemFilter("rg-paging", "Microsoft.Web/sites"), ct));
        Assert.AreEqual(2, sites);
    }

    [TestMethod]
    public async Task ARefusedCompletionDeletesNothingAndLeavesTheScanRunning()
    {
        var services = RequireDatabase();
        var ct = TestContext.CancellationToken;
        var scope = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-refused");

        var first = await InScopeAsync<InventorySync, int>(services, s => s.StartAsync(scope, ct));
        await InScopeAsync<InventorySync>(services, s => s.ApplyBatchAsync(first, scope, [Resource("one", scope: scope), Resource("two", scope: scope)], ct));
        await InScopeAsync<InventorySync, int>(services, s => s.CompleteAsync(first, scope, 2, ct));

        // A scan that saw nothing would delete both rows: refused, inside the transaction, before any delete.
        var second = await InScopeAsync<InventorySync, int>(services, s => s.StartAsync(scope, ct));
        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => InScopeAsync<InventorySync, int>(services, s => s.CompleteAsync(second, scope, 0, ct)));

        Assert.AreEqual("inventory.removal_implausible", error.Code);
        Assert.AreEqual(2, await ReadAsAdminAsync<int>(services, q => q.CountAsync(new InventoryItemFilter("rg-refused"), ct)));

        // Completing again is safe: a finished scan returns what it removed and changes nothing.
        Assert.AreEqual(0, await InScopeAsync<InventorySync, int>(services, s => s.CompleteAsync(first, scope, 2, ct)));
    }

    [TestMethod]
    public async Task ARefusedCompletionThenFailedStoresItsCodeAndKeepsTheRows()
    {
        var services = RequireDatabase();
        var ct = TestContext.CancellationToken;
        var scope = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-refused-code");

        var first = await InScopeAsync<InventorySync, int>(services, s => s.StartAsync(scope, ct));
        await InScopeAsync<InventorySync>(services, s => s.ApplyBatchAsync(first, scope, [Resource("one", scope: scope), Resource("two", scope: scope)], ct));
        await InScopeAsync<InventorySync, int>(services, s => s.CompleteAsync(first, scope, 2, ct));

        // As InventorySyncCoordinator does: the refused completion rolls back, then FailAsync runs in its own scope.
        var second = await InScopeAsync<InventorySync, int>(services, s => s.StartAsync(scope, ct));
        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => InScopeAsync<InventorySync, int>(services, s => s.CompleteAsync(second, scope, 0, ct)));
        await InScopeAsync<InventorySync>(services, s => s.FailAsync(second, 0, error.Code, ct));

        var stored = await InScopeAsync<IInventoryScanRepository, InventoryScan?>(services, r => r.GetForUpdateAsync(second, ct));
        Assert.AreEqual(InventoryScanStatus.Failed, stored?.Status);
        Assert.AreEqual(InventoryScan.RemovalImplausibleCode, stored?.FailureCode);
        Assert.AreEqual(2, await ReadAsAdminAsync<int>(services, q => q.CountAsync(new InventoryItemFilter("rg-refused-code"), ct)));

        var perGroup = await ReadAsAdminAsync<IReadOnlyList<InventoryScanDto>>(services, q => q.ListLatestFailedScanPerGroupAsync(ct));
        var dto = Assert.ContainsSingle(perGroup.Where(s => s.ResourceGroup == "rg-refused-code"));
        Assert.AreEqual(InventoryScanStatus.Failed, dto.Status);
        Assert.AreEqual(InventoryScan.RemovalImplausibleCode, dto.FailureCode);
    }

    [TestMethod]
    public async Task OnlyGroupsWhoseNewestScanFailedAreListedInGroupOrder()
    {
        var services = RequireDatabase();
        var ct = TestContext.CancellationToken;
        var groupA = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-latest-a");
        var groupB = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-latest-b");

        var oldA = await StartAsync(services, groupA);
        await InScopeAsync<InventorySync>(services, s => s.FailAsync(oldA, 0, InventoryScan.ScanErrorCode, ct));
        var newA = await StartAsync(services, groupA);
        await InScopeAsync<InventorySync, int>(services, s => s.CompleteAsync(newA, groupA, 0, ct));
        var onlyB = await StartAsync(services, groupB);
        await InScopeAsync<InventorySync>(services, s => s.FailAsync(onlyB, 0, InventoryScan.RemovalImplausibleCode, ct));
        var onlyFirst = await StartAsync(services, ResourceGroupScope.Create(Scope.SubscriptionId, "rg-latest-0"));
        await InScopeAsync<InventorySync>(services, s => s.FailAsync(onlyFirst, 0, InventoryScan.ScanErrorCode, ct));

        var perGroup = await ReadAsAdminAsync<IReadOnlyList<InventoryScanDto>>(services, q => q.ListLatestFailedScanPerGroupAsync(ct));

        var mine = perGroup.Where(s => s.ResourceGroup.StartsWith("rg-latest-", StringComparison.Ordinal)).ToList();
        Assert.AreEqual(
            "rg-latest-0|Failed|inventory.scan_error;rg-latest-b|Failed|inventory.removal_implausible",
            string.Join(';', mine.Select(s => $"{s.ResourceGroup}|{s.Status}|{s.FailureCode}")),
            "rg-latest-a's failure was superseded by a newer completed scan; rg-latest-0, scanned last, comes first.");
    }

    [TestMethod]
    public async Task TheTypeListHasEachTypeOnceIgnoringCaseInTypeOrder()
    {
        var services = RequireDatabase();
        var ct = TestContext.CancellationToken;
        var scope = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-types");
        var scan = await InScopeAsync<InventorySync, int>(services, s => s.StartAsync(scope, ct));
        await InScopeAsync<InventorySync>(services, s => s.ApplyBatchAsync(scan, scope,
            [Resource("b-one", "Aatypes.Beta/things", scope), Resource("a-one", "Aatypes.Alpha/things", scope),
             Resource("a-two", "aatypes.alpha/things", scope), Resource("a-three", "Aatypes.Alpha/things", scope)], ct));

        var types = await ReadAsAdminAsync<IReadOnlyList<string>>(services, q => q.ListTypesAsync(includeHidden: false, ct));

        var ours = types.Where(type => type.StartsWith("Aatypes.", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.HasCount(2, ours, string.Join(", ", ours));
        Assert.AreEqual("aatypes.alpha/things", ours[0], ignoreCase: true);
        Assert.AreEqual("Aatypes.Beta/things", ours[1]);
        Assert.HasCount(types.Count, types.Distinct(StringComparer.OrdinalIgnoreCase), "A type differing only in case is listed twice.");
    }

    [TestMethod]
    public async Task TheTypeListStopsAtItsCap()
    {
        var services = RequireDatabase();
        var ct = TestContext.CancellationToken;
        var scope = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-many-types");
        var scan = await InScopeAsync<InventorySync, int>(services, s => s.StartAsync(scope, ct));
        await InScopeAsync<InventorySync>(services, s => s.ApplyBatchAsync(scan, scope,
            [.. Enumerable.Range(0, InventoryItem.TypesMaxCount + 1).Select(n => Resource($"r-{n}", $"Captypes.T{n:D3}/things", scope))], ct));

        var types = await ReadAsAdminAsync<IReadOnlyList<string>>(services, q => q.ListTypesAsync(includeHidden: false, ct));

        Assert.HasCount(InventoryItem.TypesMaxCount, types);
    }

    [TestMethod]
    public async Task ByDefaultTheCountAndThePagesLeaveOutHiddenTypesAndShowingHiddenTypesBringsThemBack()
    {
        var services = RequireDatabase();
        var ct = TestContext.CancellationToken;
        var scope = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-hidden-types");
        var scan = await StartAsync(services, scope);
        await InScopeAsync<InventorySync>(services, s => s.ApplyBatchAsync(scan, scope,
            [Resource("a-site", "Microsoft.Web/sites", scope), Resource("b-group", "Microsoft.Insights/actionGroups", scope),
             Resource("c-db", "Microsoft.Sql/servers/databases", scope), Resource("d-detector", "microsoft.alertsmanagement/smartdetectoralertrules", scope),
             Resource("e-domain", "MICROSOFT.COMMUNICATION/EMAILSERVICES/DOMAINS", scope), Resource("f-gadget", "Contoso.Widgets/gadgets", scope),
             Resource("a-site", "Microsoft.Insights/metricAlerts", scope)], ct));
        var shown = new InventoryItemFilter(scope.ResourceGroupName);
        var withHidden = shown with { IncludeHidden = true };

        Assert.AreEqual(3, await CountAsync(services, shown));
        Assert.AreEqual("a-site,c-db,f-gadget", Names(await ListAsync(services, shown, InventoryItemSort.Name)));
        Assert.AreEqual(7, await CountAsync(services, withHidden));
        Assert.AreEqual("a-site,a-site,b-group,c-db,d-detector,e-domain,f-gadget", Names(await ListAsync(services, withHidden, InventoryItemSort.Name)));
        Assert.AreEqual(0, await CountAsync(services, shown with { Type = "microsoft.insights/actiongroups" }), "A hidden type asked for by name stays hidden.");
        Assert.AreEqual(1, await CountAsync(services, withHidden with { Type = "microsoft.insights/actiongroups" }));

        // Invariant 3: one row a page walks every row once, the two "a-site" rows told apart by Id.
        var oneByOne = new List<InventoryItemDto>();
        for (var index = 0; index < 7; index++)
        {
            oneByOne.AddRange(await ListAsync(services, withHidden, InventoryItemSort.Name, descending: true, startIndex: index, count: 1));
        }

        Assert.AreEqual("f-gadget,e-domain,d-detector,c-db,b-group,a-site,a-site", Names(oneByOne));
        Assert.HasCount(7, oneByOne.Select(row => row.ResourceId).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task HidingTypesKeepsThePageCapped()
    {
        var services = RequireDatabase();
        var ct = TestContext.CancellationToken;
        var scope = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-hidden-cap");
        var scan = await StartAsync(services, scope);
        await InScopeAsync<InventorySync>(services, s => s.ApplyBatchAsync(scan, scope,
            [.. Enumerable.Range(0, PageRequest<InventoryItemSort>.MaxCount + 2).Select(n => Resource($"site-{n:D3}", "Microsoft.Web/sites", scope)),
             .. Enumerable.Range(0, 3).Select(n => Resource($"alert-{n}", "Microsoft.Insights/metricAlerts", scope))], ct));
        var shown = new InventoryItemFilter(scope.ResourceGroupName);
        var withHidden = shown with { IncludeHidden = true };

        Assert.AreEqual(PageRequest<InventoryItemSort>.MaxCount + 2, await CountAsync(services, shown));
        Assert.AreEqual(PageRequest<InventoryItemSort>.MaxCount + 5, await CountAsync(services, withHidden));
        Assert.HasCount(PageRequest<InventoryItemSort>.MaxCount, await ListAsync(services, shown, InventoryItemSort.Name, count: 1000));
        Assert.HasCount(PageRequest<InventoryItemSort>.MaxCount, await ListAsync(services, withHidden, InventoryItemSort.Name, count: 1000));
    }

    [TestMethod]
    public async Task AReadSelectorThatReturnsAnEntityIsRejected()
    {
        var services = RequireDatabase();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => InScopeAsync<IInventoryItemRepository, IReadOnlyList<InventoryItem>>(services,
            r => r.ListPageAsync(new InventoryItemFilter(), InventoryScope.All, new PageRequest<InventoryItemSort>(0, 10, InventoryItemSort.Name, false), i => i, TestContext.CancellationToken)));

        // An anonymous wrapper around the entity is caught too (the guard checks the static result type).
        await using var scope = services.CreateAsyncScope();
        var scans = scope.ServiceProvider.GetRequiredService<IInventoryScanRepository>();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => scans.GetLatestAsync(InventoryScope.All, s => new { Scan = s }, TestContext.CancellationToken));
    }

    private async Task<int> StartAsync(ServiceProvider services, ResourceGroupScope? scope = null) =>
        await InScopeAsync<InventorySync, int>(services, s => s.StartAsync(scope ?? Scope, TestContext.CancellationToken));

    private async Task<IReadOnlyList<InventoryItemDto>> ListAsync(ServiceProvider services, InventoryItemFilter filter, InventoryItemSort sort, bool descending = false, int startIndex = 0, int count = 50) =>
        await ReadAsAdminAsync<IReadOnlyList<InventoryItemDto>>(services,
            q => q.ListPageAsync(filter, new PageRequest<InventoryItemSort>(startIndex, count, sort, descending), TestContext.CancellationToken));

    private Task<int> CountAsync(ServiceProvider services, InventoryItemFilter filter) =>
        ReadAsAdminAsync<int>(services, q => q.CountAsync(filter, TestContext.CancellationToken));

    private static string Names(IEnumerable<InventoryItemDto> rows) => string.Join(',', rows.Select(r => r.Name));

    private static async Task<TResult> InScopeAsync<TService, TResult>(ServiceProvider services, Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        await using var scope = services.CreateAsyncScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private static async Task InScopeAsync<TService>(ServiceProvider services, Func<TService, Task> operation)
        where TService : notnull
    {
        await using var scope = services.CreateAsyncScope();
        await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private static async Task<TResult> ReadAsAdminAsync<TResult>(ServiceProvider services, Func<InventoryQueries, Task<TResult>> read)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignInAsAdmin();
        return await read(scope.ServiceProvider.GetRequiredService<InventoryQueries>());
    }

    private static ServiceProvider RequireDatabase()
    {
        if (s_services is null)
        {
            Assert.Inconclusive("SQL integration tests are off. Set DEVOPSAPP_SQL_TESTS=1 to run them locally.");
        }

        return s_services;
    }

    private static InventoryResource Resource(string name, string type = "Microsoft.Web/sites", ResourceGroupScope? scope = null, string location = "westeurope")
    {
        scope ??= Scope;
        return new InventoryResource(
            $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}/providers/{type}/{name}",
            name, type, location, new Dictionary<string, string> { ["owner"] = "test" });
    }

    /// <summary>
    /// The inventory is written by a job, not a person: nothing in a sync scope may read the user. Reads are a page's,
    /// so they run as an Admin, the role-checked path the page takes over the whole inventory.
    /// </summary>
    private sealed class ScopeUser : ICurrentUser
    {
        private string[]? _roles;

        public int UserId => throw NoUser();

        public Guid ObjectId => throw NoUser();

        public IReadOnlyList<string> Roles => _roles ?? throw NoUser();

        public void SignInAsAdmin() => _roles = [AppRoles.Admin];

        private static InvalidOperationException NoUser() => new("The inventory sync must not need a signed-in user.");
    }
}
