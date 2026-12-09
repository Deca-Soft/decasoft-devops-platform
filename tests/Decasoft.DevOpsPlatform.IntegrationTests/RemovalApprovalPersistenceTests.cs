using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: the guards count the whole inventory, and the ledger rows can't be deleted between tests.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed partial class RemovalApprovalPersistenceTests
{
    private static readonly Guid Subscription = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly ResourceGroupScope GroupA = ResourceGroupScope.Create(Subscription, "rg-a");
    private static readonly ResourceGroupScope GroupB = ResourceGroupScope.Create(Subscription, "rg-b");
    private static readonly DateTimeOffset RefusedAt = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);

    private readonly LostCommitAnswer _commits = new();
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
        services.ConfigureDbContext<PlatformDbContext>(options => options.AddInterceptors(_commits));
        services.AddScoped<ScopeUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ScopeUser>());
        // The Entra check is off, as in Development: these tests are about the approval's SQL, the check has its own tests.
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
    public async Task ARefusedScanIsListedAndItsApprovalIsUsedByTheNextRunWithTwoLedgerRows()
    {
        var ct = TestContext.CancellationToken;
        var adminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], ct));
        await RunScanAsync(GroupA, 10);
        await Assert.ThrowsExactlyAsync<DomainException>(() => RunScanAsync(GroupA, 4));
        var refused = Assert.ContainsSingle((await ListAsync()).Refusals);
        Assert.AreEqual("GroupScan|rg-a|10|6|Refused", $"{refused.Guard}|{refused.ResourceGroup}|{refused.Total}|{refused.Removing}|{refused.Status}");

        await ApproveAsync(adminId, refused);
        var removed = await RunScanAsync(GroupA, 4);

        Assert.AreEqual(6, removed);
        Assert.AreEqual(4, await RowsAsync());
        Assert.IsEmpty((await ListAsync()).Refusals);
        var ledger = await LedgerAsync();
        Assert.AreEqual(
            $"{AuditEntry.InventoryRemovalApproved}|{adminId}|GroupScan|rg-a|10|6;{AuditEntry.InventoryRemovalApprovalUsed}|{adminId}|GroupScan|rg-a|10|6",
            string.Join(';', ledger.Select(a => $"{a.Action}|{a.ActorUserId}|{a.RemovalGuard}|{a.ResourceGroup}|{a.Total}|{a.Removing}")));
        Assert.IsTrue(ledger.All(a => a.RemovalHash is { Length: InventoryRemovalRefusal.RemovalHashLength }), "Both rows record which rows the approval covered.");
        CollectionAssert.AreEqual(ledger[0].RemovalHash, ledger[1].RemovalHash);
    }

    [TestMethod]
    public async Task ARefusedUnconfiguredRemovalIsListedAndItsApprovalIsUsedByTheNextRun()
    {
        var ct = TestContext.CancellationToken;
        var adminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], ct));
        var runId = await StartRunAsync();
        await ScanAsync(GroupA, 1, runId);
        await ScanAsync(GroupB, 10, runId);
        var refusedIn = await StartRunAsync();
        await Assert.ThrowsExactlyAsync<DomainException>(() => RemoveUnconfiguredAsync(refusedIn));
        var refused = Assert.ContainsSingle((await ListAsync()).Refusals);
        Assert.AreEqual("UnconfiguredGroups||11|10", $"{refused.Guard}|{refused.ResourceGroup}|{refused.Total}|{refused.Removing}");

        await ApproveAsync(adminId, refused);
        var removals = await RemoveUnconfiguredAsync(await StartRunAsync());

        Assert.AreEqual("rg-b:10", string.Join(';', removals.Select(r => $"{r.ResourceGroup}:{r.ItemsRemoved}")));
        Assert.AreEqual(1, await RowsAsync());
        var ledger = await LedgerAsync();
        Assert.HasCount(2, ledger);
        Assert.IsTrue(ledger.All(a => a.RemovedGroups == $"{Subscription:D}/rg-b:10"), "Both rows name the groups the approval covered.");
    }

    [TestMethod]
    public async Task TheAuditTableIsAnAppendOnlyLedger()
    {
        var ct = TestContext.CancellationToken;
        var adminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], ct));
        await RunScanAsync(GroupA, 10);
        await Assert.ThrowsExactlyAsync<DomainException>(() => RunScanAsync(GroupA, 4));
        await ApproveAsync(adminId, (await ListAsync()).Refusals.Single());

        var kind = await ScalarAsync<string>("SELECT [ledger_type_desc] AS [Value] FROM [sys].[tables] WHERE [name] = N'AuditEntries'");

        Assert.AreEqual("APPEND_ONLY_LEDGER_TABLE", kind);
        await Assert.ThrowsAsync<SqlException>(() => SqlAsync("UPDATE [AuditEntries] SET [Total] = 0"));
        await Assert.ThrowsAsync<SqlException>(() => SqlAsync("DELETE FROM [AuditEntries]"));
        Assert.HasCount(1, await LedgerAsync());
    }

    [TestMethod]
    public async Task TheUnconfiguredGroupsHaveOneRefusalRowAtMost()
    {
        await AddRefusalAsync(InventoryRemovalRefusal.ForUnconfiguredGroups(Guid.NewGuid(), InventoryRemovalRefusalReason.Implausible, 11, 10, null, null, inventoryRunId: null, RefusedAt));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(
            () => AddRefusalAsync(InventoryRemovalRefusal.ForUnconfiguredGroups(Guid.NewGuid(), InventoryRemovalRefusalReason.Implausible, 12, 10, null, null, inventoryRunId: null, RefusedAt)));

        Assert.AreEqual(PersistenceErrorCodes.DuplicateKey, error.Code, "Both target columns are NULL; the unique index must still match them.");
    }

    [TestMethod]
    public async Task ARefusalTheJobChangedMeanwhileIsNotApproved()
    {
        var ct = TestContext.CancellationToken;
        var adminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], ct));
        await RunScanAsync(GroupA, 10);
        await Assert.ThrowsExactlyAsync<DomainException>(() => RunScanAsync(GroupA, 4));
        var seen = (await ListAsync()).Refusals.Single();
        await Assert.ThrowsExactlyAsync<DomainException>(() => RunScanAsync(GroupA, 3));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => ApproveAsync(adminId, seen));

        Assert.AreEqual(InventoryRemovalRefusal.VersionConflictCode, error.Code);
        Assert.IsEmpty(await LedgerAsync());
    }

    [TestMethod]
    public async Task TwoUsesOfOneApprovalCollideOnItsVersion()
    {
        var ct = TestContext.CancellationToken;
        var adminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], ct));
        await RunScanAsync(GroupA, 10);
        await Assert.ThrowsExactlyAsync<DomainException>(() => RunScanAsync(GroupA, 4));
        var refusalId = (await ListAsync()).Refusals.Single().InventoryRemovalRefusalId;
        await ApproveAsync(adminId, (await ListAsync()).Refusals.Single());
        var services = _services!;
        await using var first = services.CreateAsyncScope();
        await using var second = services.CreateAsyncScope();
        var firstCopy = (await first.ServiceProvider.GetRequiredService<IInventoryRemovalRefusalRepository>().GetForUpdateAsync(refusalId, ct))!;
        var secondCopy = (await second.ServiceProvider.GetRequiredService<IInventoryRemovalRefusalRepository>().GetForUpdateAsync(refusalId, ct))!;
        var runId = firstCopy.LatestRunIdAtApproval!.Value;
        firstCopy.Use(firstCopy.RemovalHash!, runId, anotherRunSinceApproval: false, firstCopy.ApprovedAtUtc!.Value);
        secondCopy.Use(secondCopy.RemovalHash!, runId, anotherRunSinceApproval: false, secondCopy.ApprovedAtUtc!.Value);
        await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveAsync(ct);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveAsync(ct));

        Assert.AreEqual(PersistenceErrorCodes.ConcurrencyConflict, error.Code);
    }

    [TestMethod]
    public async Task ADeleteThatFailsAfterTheUseIsAuditedLeavesNoLedgerRowAndTheApprovalStanding()
    {
        var ct = TestContext.CancellationToken;
        var adminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], ct));
        await RunScanAsync(GroupA, 10);
        await Assert.ThrowsExactlyAsync<DomainException>(() => RunScanAsync(GroupA, 4));
        await ApproveAsync(adminId, (await ListAsync()).Refusals.Single());
        // Test database only: stands in for any failure of the delete statement after the ledger row was saved.
        await SqlAsync("CREATE TRIGGER [TR_Test_FailDelete] ON [InventoryItems] INSTEAD OF DELETE AS THROW 50001, N'The delete failed.', 1;");

        await Assert.ThrowsAsync<Exception>(() => RunScanAsync(GroupA, 4));

        Assert.AreEqual(AuditEntry.InventoryRemovalApproved, Assert.ContainsSingle(await LedgerAsync()).Action);
        Assert.AreEqual(InventoryRemovalRefusalStatus.Approved, (await ListAsync()).Refusals.Single().Status);
        Assert.AreEqual(10, await RowsAsync());
    }

    private async Task<int> RunScanAsync(ResourceGroupScope scope, int count) => await ScanAsync(scope, count, await StartRunAsync());

    private Task<int> StartRunAsync() =>
        InScopeAsync<InventoryRuns, int>(async runs => (await runs.StartAsync(Guid.NewGuid(), TestContext.CancellationToken)).InventoryRunId);

    private async Task<int> ScanAsync(ResourceGroupScope scope, int count, int runId)
    {
        var ct = TestContext.CancellationToken;
        var scan = await InScopeAsync<InventorySync, int>(s => s.StartAsync(scope, runId, ct));
        IReadOnlyList<InventoryResource> batch = [.. Enumerable.Range(0, count).Select(n => new InventoryResource(
            $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}/providers/Microsoft.Web/sites/site-{n}",
            $"{scope.ResourceGroupName}-{n}", "Microsoft.Web/sites", "westeurope", new Dictionary<string, string>()))];
        await InScopeAsync<InventorySync>(s => s.ApplyBatchAsync(scan, scope, batch, ct));
        return await InScopeAsync<InventorySync, int>(s => s.CompleteAsync(scan, scope, count, ct));
    }

    private Task<IReadOnlyList<UnconfiguredGroupRemoval>> RemoveUnconfiguredAsync(int runId) =>
        InScopeAsync<InventorySync, IReadOnlyList<UnconfiguredGroupRemoval>>(s => s.RemoveUnconfiguredGroupsAsync([GroupA], runId, TestContext.CancellationToken));

    private async Task<InventoryRemovalRefusalsDto> ListAsync()
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(userId: null, AppRoles.Admin);
        return await scope.ServiceProvider.GetRequiredService<InventoryRemovalApprovals>().ListOpenAsync(TestContext.CancellationToken);
    }

    private async Task ApproveAsync(int adminId, InventoryRemovalRefusalDto refusal)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(adminId, AppRoles.Admin);
        await scope.ServiceProvider.GetRequiredService<InventoryRemovalApprovals>()
            .ApproveAsync(refusal.InventoryRemovalRefusalId, refusal.Version, Guid.NewGuid(), TestContext.CancellationToken);
    }

    private async Task AddRefusalAsync(InventoryRemovalRefusal refusal)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IInventoryRemovalRefusalRepository>().Add(refusal);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
    }

    private Task<int> RowsAsync() =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<InventoryItem>().CountAsync(TestContext.CancellationToken));

    private Task<List<AuditEntry>> LedgerAsync() =>
        InScopeAsync<PlatformDbContext, List<AuditEntry>>(db => db.Set<AuditEntry>().OrderBy(a => a.Id).ToListAsync(TestContext.CancellationToken));

    private Task<T> ScalarAsync<T>(string sql) =>
        InScopeAsync<PlatformDbContext, T>(db => db.Database.SqlQueryRaw<T>(sql).SingleAsync(TestContext.CancellationToken));

    private Task SqlAsync(string sql) =>
        InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlRawAsync(sql, TestContext.CancellationToken));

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

    // The job's steps run with no user, as in BackgroundOperationRunner; the page's run as the user signed in here.
    private sealed class ScopeUser : ICurrentUser
    {
        private int? _userId;
        private string[]? _roles;

        public int UserId => _userId ?? throw NoUser();

        public Guid ObjectId => throw NoUser();

        public IReadOnlyList<string> Roles => _roles ?? throw NoUser();

        public void SignIn(int? userId, string role)
        {
            _userId = userId;
            _roles = [role];
        }

        private static InvalidOperationException NoUser() => new("The inventory sync must not need a signed-in user.");
    }
}
