using System.Globalization;
using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: ledger rows can't be deleted between tests.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed partial class ProjectPersistenceTests
{
    private static readonly Guid Subscription = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid OtherSubscription = Guid.Parse("55555555-5555-5555-5555-000000000002");
    private static readonly Guid PaymentsMember = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid BillingMember = Guid.Parse("11111111-0000-0000-0000-000000000002");
    private static readonly Guid AuditMember = Guid.Parse("11111111-0000-0000-0000-000000000003");
    private static readonly string[] SharingNames = ["Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf"];

    private readonly LostCommitAnswer _commits = new();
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
        services.AddTestStepUpEvidence();
        services.AddPersistence($"{TestSqlServer.ConnectionString};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.ConfigureDbContext<PlatformDbContext>(options => options.AddInterceptors(_commits));
        services.AddScoped<ScopeUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<ScopeUser>());
        // The Entra check is off, as in Development: these tests are about the SQL, the check has its own tests.
        services.AddSingleton<IEntraDirectory>(new Decasoft.DevOpsPlatform.WebTests.EntitledEntraDirectory());
        services.AddSingleton(new EntraCheckSettings(Application: null));
        services.AddSingleton<IInventorySyncTrigger>(new NoScans());
        services.AddSingleton(new InventoryConfiguredGroups([ResourceGroupScope.Create(Subscription, "rg-configured"), ResourceGroupScope.Create(Subscription, "rg-unmapped")]));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await using (var scope = _services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync(TestContext.CancellationToken);
        }

        _adminId = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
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
    public async Task ADoubleCreateMakesOneProjectAndOneAuditRow()
    {
        var create = new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments");

        var first = await AdminAsync((s, ct) => s.CreateProjectAsync(create, ct));
        var second = await AdminAsync((s, ct) => s.CreateProjectAsync(create, ct));

        Assert.AreEqual(first, second);
        Assert.AreEqual(1, await CountAsync<Project>());
        Assert.AreEqual(AuditEntry.ProjectCreated, Assert.ContainsSingle(await LedgerAsync()).Action);
    }

    [TestMethod]
    public async Task EveryChangeIsAuditedWithItsSubjectAndWhatChangedAndStampsTheRow()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        await AdminAsync((s, ct) => s.RenameProjectAsync(new RenameProjectCommand(Guid.NewGuid(), projectId, 0, "Payments team"), ct));
        var environmentId = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 1, "Production", Subscription, "rg-pay", EnvironmentKind.Prod, true), ct));
        await AdminAsync((s, ct) => s.ChangeEnvironmentAsync(new ChangeEnvironmentCommand(Guid.NewGuid(), environmentId, 0, "Prod", Subscription, "rg-pay-prod", EnvironmentKind.Other, true), ct));
        var memberId = await AdminAsync((s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), projectId, 2, Guid.Parse("66666666-6666-6666-6666-666666666666")), ct));
        await AdminAsync((s, ct) => s.RemoveMemberAsync(new RemoveMemberCommand(Guid.NewGuid(), memberId, 0), ct));
        await AdminAsync((s, ct) => s.RemoveEnvironmentAsync(new RemoveEnvironmentCommand(Guid.NewGuid(), environmentId, 1), ct));
        await AdminAsync((s, ct) => s.DeleteProjectAsync(new DeleteProjectCommand(Guid.NewGuid(), projectId, 3), ct));

        var ledger = await LedgerAsync();
        Assert.AreEqual(
            $"project.created|Project|{projectId};project.renamed|Project|{projectId};project.environment_added|Environment|{environmentId};"
            + $"project.environment_changed|Environment|{environmentId};project.member_added|Member|{memberId};project.member_removed|Member|{memberId};"
            + $"project.environment_removed|Environment|{environmentId};project.deleted|Project|{projectId}",
            string.Join(';', ledger.Select(a => $"{a.Action}|{a.Subject}|{a.SubjectId}")));
        Assert.IsTrue(ledger.All(a => a.ActorUserId == _adminId));
        Assert.AreEqual(
            """{"before":{"projectId":1,"name":"Production","subscriptionId":"55555555-5555-5555-5555-555555555555","resourceGroup":"rg-pay","kind":"Prod","isProduction":true},"after":{"projectId":1,"name":"Prod","subscriptionId":"55555555-5555-5555-5555-555555555555","resourceGroup":"rg-pay-prod","kind":"Other","isProduction":true}}""",
            ledger[3].ChangeJson);
        Assert.AreEqual(0, await CountAsync<Project>() + await CountAsync<ProjectEnvironment>() + await CountAsync<ProjectMember>());
        Assert.AreEqual(4, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [ProjectsHistory]"), "Created, renamed, two children added, deleted: the temporal history keeps every earlier row.");
        Assert.AreEqual(0, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [AuditEntries] WHERE [ChangeJson] LIKE N'%66666666-6666-6666-6666-666666666666%'"),
            "The append-only ledger never holds a member's object ID.");
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [ProjectMembersHistory] WHERE [MemberObjectId] = '66666666-6666-6666-6666-666666666666'"),
            "It stays in the temporal history, which can be purged.");
    }

    [TestMethod]
    public async Task AnEnvironmentWithAChangeRequestIsKeptEvenWhenTheRequestIsClosed()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var environmentId = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 0, "Production", Subscription, "rg-pay", EnvironmentKind.Prod, true), ct));
        await using (var scope = _services!.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_adminId, AppRoles.Admin, Guid.NewGuid());
            var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetForUpdateAsync(projectId, TestContext.CancellationToken);
            var request = ChangeRequest.Create(Guid.NewGuid(), project!, environmentId, "storage-private", "data01", _adminId);
            request.Cancel(request.Version);
            scope.ServiceProvider.GetRequiredService<IChangeRequestRepository>().Add(request);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        }

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            AdminAsync((s, ct) => s.RemoveEnvironmentAsync(new RemoveEnvironmentCommand(Guid.NewGuid(), environmentId, 0), ct)));

        Assert.AreEqual(ProjectErrorCodes.EnvironmentHasChangeRequests, refused.Code);
        Assert.AreEqual(1, await CountAsync<ProjectEnvironment>());
        Assert.AreEqual(AuditEntry.EnvironmentAdded, (await LedgerAsync())[^1].Action, "A refused removal is not audited.");
    }

    [TestMethod]
    public async Task ARequestCreatedAfterTheRemovalsCheckStillKeepsTheEnvironment()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var environmentId = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 0, "Production", Subscription, "rg-pay", EnvironmentKind.Prod, true), ct));

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(async () =>
        {
            await using var scope = _services!.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_adminId, AppRoles.Admin, Guid.NewGuid());
            var racing = new RequestCreatedAfterTheCheck(scope.ServiceProvider.GetRequiredService<IChangeRequestRepository>(), () => CreateRequestAsync(projectId, environmentId));
            var administration = ActivatorUtilities.CreateInstance<ProjectAdministration>(scope.ServiceProvider, racing);
            await administration.RemoveEnvironmentAsync(new RemoveEnvironmentCommand(Guid.NewGuid(), environmentId, 0), TestContext.CancellationToken);
        });

        Assert.AreEqual($"{ProjectErrorCodes.EnvironmentHasChangeRequests}|{DomainErrorKind.Rule}", $"{refused.Code}|{refused.Kind}");
        Assert.AreEqual(1, await CountAsync<ProjectEnvironment>());
        Assert.AreEqual(1, await CountAsync<ChangeRequest>());
        Assert.AreEqual(AuditEntry.EnvironmentAdded, (await LedgerAsync())[^1].Action, "A refused removal is not audited.");
    }

    // The translation is for a removal only: a request naming an environment that is gone is not "an environment with requests".
    [TestMethod]
    public async Task ARequestForARemovedEnvironmentIsNotTranslatedAsAnEnvironmentWithRequests()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var environmentId = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 0, "Production", Subscription, "rg-pay", EnvironmentKind.Prod, true), ct));
        await AdminAsync((s, ct) => s.RemoveEnvironmentAsync(new RemoveEnvironmentCommand(Guid.NewGuid(), environmentId, 0), ct));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => CreateRequestAsync(projectId, environmentId));

        Assert.AreEqual($"{ChangeRequestErrorCodes.EnvironmentNotFound}|{DomainErrorKind.NotFound}", $"{error.Code}|{error.Kind}");
    }

    [TestMethod]
    public async Task AProjectNameIsUniqueIgnoringCase()
    {
        var payments = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var billing = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "billing", "Billing"), ct));

        var created = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments-2", "PAYMENTS"), ct)));
        var renamed = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            AdminAsync((s, ct) => s.RenameProjectAsync(new RenameProjectCommand(Guid.NewGuid(), billing, 0, "payments"), ct)));
        await AdminAsync((s, ct) => s.RenameProjectAsync(new RenameProjectCommand(Guid.NewGuid(), payments, 0, "PAYMENTS"), ct));

        Assert.AreEqual($"{ProjectErrorCodes.NameTaken}|{ProjectErrorCodes.NameTaken}", $"{created.Code}|{renamed.Code}");
        Assert.AreEqual("Billing;PAYMENTS", string.Join(';', (await AdminAsync((s, ct) => s.ListAsync(ct))).Projects.Select(p => p.Name)), "A project may change the case of its own name.");
        Assert.HasCount(3, await LedgerAsync());
    }

    [TestMethod]
    [DataRow("billing", "PAYMENTS", ProjectErrorCodes.NameTaken, DisplayName = "The other save took the name")]
    [DataRow("payments", "Billing", PersistenceErrorCodes.DuplicateKey, DisplayName = "The other save took the key")]
    public async Task ACreateThatLosesARaceIsRefusedForWhatTheOtherSaveTook(string key, string name, string expected)
    {
        var connectionString = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.Database.GetConnectionString()!));
        // As Azure SQL runs: the create's name check reads past the other save's uncommitted row, then its insert waits on it.
        await SqlAsync("ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;");
        SqlConnection.ClearAllPools();
        await using var other = new SqlConnection(connectionString);
        await other.OpenAsync(TestContext.CancellationToken);
        await using var otherSave = (SqlTransaction)await other.BeginTransactionAsync(TestContext.CancellationToken);
        await using (var insert = new SqlCommand(
            "INSERT INTO [Projects] ([CreationKey], [Key], [Name], [NameKey], [CreatedAtUtc], [CreatedByUserId], [Version]) VALUES (NEWID(), N'payments', N'Payments', N'PAYMENTS', SYSDATETIMEOFFSET(), @user, 0);",
            other,
            otherSave))
        {
            insert.Parameters.AddWithValue("@user", _adminId);
            await insert.ExecuteNonQueryAsync(TestContext.CancellationToken);
        }

        int otherSession;
        await using (var session = new SqlCommand("SELECT @@SPID;", other, otherSave))
        {
            otherSession = Convert.ToInt32(await session.ExecuteScalarAsync(TestContext.CancellationToken), CultureInfo.InvariantCulture);
        }

        var creating = AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), key, name), ct));
        await WaitUntilBlockedByAsync(connectionString, otherSession);
        await otherSave.CommitAsync(TestContext.CancellationToken);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => creating);

        Assert.AreEqual(expected, error.Code);
        Assert.AreEqual(1, await CountAsync<Project>());
        Assert.IsEmpty(await LedgerAsync());
    }

    [TestMethod]
    public async Task TheDatabaseRefusesASecondNameEvenIfTwoSavesRace()
    {
        await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_adminId, AppRoles.Admin, Guid.NewGuid());
        scope.ServiceProvider.GetRequiredService<IProjectRepository>().Add(Project.Create(Guid.NewGuid(), "payments-2", "payments"));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken));

        Assert.AreEqual(PersistenceErrorCodes.DuplicateKey, error.Code);
        Assert.AreEqual(1, await CountAsync<Project>());
    }

    [TestMethod]
    public async Task TheKeyColumnsHoldTheKeysCSharpComputes()
    {
        var project = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Paym\u00EBnts \uFF45\uFF55"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), project, 0, "Production", Subscription, "rg-stra\u00DFe-\uFF45\uFF55", EnvironmentKind.Prod, true), ct));

        var keys = await ScalarAsync<string>("SELECT CONCAT(p.[NameKey], N'|', e.[ResourceGroupKey]) AS [Value] FROM [Projects] p JOIN [Environments] e ON e.[ProjectId] = p.[Id]");

        Assert.AreEqual("PAYM\u00CBNTS \uFF25\uFF35|RG-STRA\u00DFE-\uFF45\uFF55", keys, "The name upper-cased invariantly; the group with only ASCII letters folded.");
    }

    [TestMethod]
    public async Task TheRowsCarryTheirCreatorAndLastEditorFromTheSignedInUser()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        await AdminAsync((s, ct) => s.RenameProjectAsync(new RenameProjectCommand(Guid.NewGuid(), projectId, 0, "Payments team"), ct));

        var stamps = await InScopeAsync<PlatformDbContext, string>(async db => await db.Set<Project>()
            .Select(p => $"{p.CreatedByUserId}|{p.ModifiedByUserId}|{p.Version}")
            .SingleAsync(TestContext.CancellationToken));

        Assert.AreEqual($"{_adminId}|{_adminId}|1", stamps);
    }

    [TestMethod]
    public async Task ACreateWhoseAuditRowFailsLeavesNoProject()
    {
        // Test database only. SQL Server refuses EF's INSERT ... OUTPUT on a table with an enabled trigger (error 334)
        // before the trigger runs, so the audit insert, the transaction's second, fails after the project's either way.
        await SqlAsync("CREATE TRIGGER [TR_Test_FailAuditInsert] ON [AuditEntries] INSTEAD OF INSERT AS THROW 50001, N'The audit insert failed.', 1;");
        DbUpdateException error;
        try
        {
            error = await Assert.ThrowsExactlyAsync<DbUpdateException>(() =>
                AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "billing", "Billing"), ct)));
        }
        finally
        {
            await SqlAsync("DROP TRIGGER [TR_Test_FailAuditInsert];");
        }

        Assert.IsInstanceOfType<SqlException>(error.InnerException, "The unit of work has no translation for this failure, so it reaches the caller as it is.");
        Assert.AreEqual(nameof(AuditEntry), Assert.ContainsSingle(error.Entries).Metadata.ClrType.Name, "The audit insert is the one refused.");
        Assert.AreEqual(0, await CountAsync<Project>(), "The billing project's insert was rolled back with the audit row.");
        Assert.IsEmpty(await LedgerAsync());
    }

    [TestMethod]
    public async Task ARenamesKeyReusedToCreateAProjectIsRefusedBeforeAnyInsert()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var usedKey = Guid.NewGuid();
        await AdminAsync((s, ct) => s.RenameProjectAsync(new RenameProjectCommand(usedKey, projectId, 0, "Payments team"), ct));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(usedKey, "billing", "Billing"), ct)));

        Assert.AreEqual(ProjectErrorCodes.CreationKeyInUse, error.Code);
        Assert.AreEqual(1, await CountAsync<Project>());
        Assert.HasCount(2, await LedgerAsync());
    }

    [TestMethod]
    public async Task AnAddedEnvironmentWhoseAuditRowFailsLeavesNoEnvironmentAndTheProjectsVersion()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var usedKey = Guid.NewGuid();
        await AdminAsync((s, ct) => s.RenameProjectAsync(new RenameProjectCommand(usedKey, projectId, 0, "Payments team"), ct));

        await Assert.ThrowsExactlyAsync<DomainException>(() =>
            AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(usedKey, projectId, 1, "Production", Subscription, "rg-pay", EnvironmentKind.Prod, true), ct)));

        Assert.AreEqual(0, await CountAsync<ProjectEnvironment>());
        Assert.AreEqual(1, await InScopeAsync<PlatformDbContext, int>(db => db.Set<Project>().Select(p => p.Version).SingleAsync(TestContext.CancellationToken)));
        Assert.HasCount(2, await LedgerAsync());
    }

    [TestMethod]
    public async Task ARenameThatFailsAfterItsAuditRowLeavesNeitherTheNameNorTheRow()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        // Test database only: stands in for any failure of the update in the transaction that also inserts the audit row.
        await SqlAsync("CREATE TRIGGER [TR_Test_FailProjectUpdate] ON [Projects] AFTER UPDATE AS THROW 50001, N'The update failed.', 1;");

        await Assert.ThrowsAsync<Exception>(() =>
            AdminAsync((s, ct) => s.RenameProjectAsync(new RenameProjectCommand(Guid.NewGuid(), projectId, 0, "Payments team"), ct)));

        Assert.AreEqual("Payments", await InScopeAsync<PlatformDbContext, string>(db => db.Set<Project>().Select(p => p.Name).SingleAsync(TestContext.CancellationToken)));
        Assert.AreEqual(AuditEntry.ProjectCreated, Assert.ContainsSingle(await LedgerAsync()).Action);
    }

    // A member added by object ID alone (every row from before the snapshot columns) reads back without a name or email.
    [TestMethod]
    public async Task AMemberPickedFromTheDirectoryIsStoredWithTheNameAndEmailAndOnlyThoseReadBack()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var picked = Guid.Parse("77777777-7777-7777-7777-777777777777");
        var pasted = Guid.Parse("88888888-8888-8888-8888-888888888888");
        var name = "Zoë Ñúñez " + new string('x', ProjectMember.DisplayNameMaxLength - 10);
        var email = new string('z', ProjectMember.EmailMaxLength - 20) + "@contoso.example.com";

        var pickedId = await AdminAsync((s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), projectId, 0, picked, name, email), ct));
        await AdminAsync((s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), projectId, 1, pasted), ct));

        var members = (await AdminAsync((s, ct) => s.ListAsync(ct))).Members;
        Assert.HasCount(2, members);
        Assert.AreEqual(new ProjectMemberDto(members[0].ProjectMemberId, 0, projectId, picked, name, email), members[0], "Full length, accents kept.");
        Assert.AreEqual(new ProjectMemberDto(members[1].ProjectMemberId, 0, projectId, pasted, null, null), members[1]);
        Assert.AreEqual(0, await ScalarAsync<int>($"SELECT COUNT(*) AS [Value] FROM [AuditEntries] WHERE [ChangeJson] LIKE N'%{picked}%' OR [ChangeJson] LIKE N'%Zo%' OR [ChangeJson] LIKE N'%contoso%'"),
            "The ledger holds neither the member's object ID nor their name or email.");
        await AdminAsync((s, ct) => s.RemoveMemberAsync(new RemoveMemberCommand(Guid.NewGuid(), pickedId, 0), ct));
        Assert.AreEqual(email, await ScalarAsync<string>($"SELECT [Email] AS [Value] FROM [ProjectMembersHistory] WHERE [Id] = {pickedId}"), "The history table has the columns too.");
    }

    [TestMethod]
    public async Task ARemovalThatFailsAfterItsAuditRowLeavesTheMemberAndNoRow()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var memberId = await AdminAsync((s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), projectId, 0, Guid.NewGuid()), ct));
        await SqlAsync("CREATE TRIGGER [TR_Test_FailMemberDelete] ON [ProjectMembers] AFTER DELETE AS THROW 50001, N'The delete failed.', 1;");

        await Assert.ThrowsAsync<Exception>(() =>
            AdminAsync((s, ct) => s.RemoveMemberAsync(new RemoveMemberCommand(Guid.NewGuid(), memberId, 0), ct)));

        Assert.AreEqual(1, await CountAsync<ProjectMember>());
        Assert.HasCount(2, await LedgerAsync());
    }

    [TestMethod]
    public async Task ADeleteThatReadTheProjectBeforeAMemberWasAddedConflicts()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        await using var deleting = _services!.CreateAsyncScope();
        deleting.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_adminId, AppRoles.Admin, Guid.NewGuid());
        var stale = (await deleting.ServiceProvider.GetRequiredService<IProjectRepository>().GetForUpdateAsync(projectId, TestContext.CancellationToken))!;
        stale.ConfirmDelete(0, environments: 0, members: 0);
        deleting.ServiceProvider.GetRequiredService<IProjectRepository>().Remove(stale);
        await AdminAsync((s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), projectId, 0, Guid.NewGuid()), ct));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => deleting.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken));

        Assert.AreEqual(PersistenceErrorCodes.ConcurrencyConflict, error.Code, "Adding the member changed the project's Version, the delete's concurrency token.");
        Assert.AreEqual(1, await CountAsync<Project>());
    }

    [TestMethod]
    public async Task TwoProjectsCanEachMapTheSameGroup()
    {
        var payments = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var billing = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "billing", "Billing"), ct));

        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), payments, 0, "Production", Subscription, "Deca", EnvironmentKind.Prod, true), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), billing, 0, "Production", Subscription, "Deca", EnvironmentKind.Prod, true), ct));

        Assert.AreEqual(2, await CountAsync<ProjectEnvironment>());
        Assert.HasCount(4, await LedgerAsync());
    }

    [TestMethod]
    public async Task OneProjectCannotMapAGroupTwiceIgnoringCase()
    {
        var payments = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), payments, 0, "Production", Subscription, "Deca", EnvironmentKind.Prod, true), ct));
        var test = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), payments, 1, "Test", Subscription, "rg-test", EnvironmentKind.Prod, true), ct));

        var added = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), payments, 2, "Staging", Subscription, "DECA", EnvironmentKind.Prod, true), ct)));
        var changed = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            AdminAsync((s, ct) => s.ChangeEnvironmentAsync(new ChangeEnvironmentCommand(Guid.NewGuid(), test, 0, "Test", Subscription, "deca", EnvironmentKind.Prod, true), ct)));

        Assert.AreEqual($"{PersistenceErrorCodes.DuplicateKey}|{PersistenceErrorCodes.DuplicateKey}", $"{added.Code}|{changed.Code}");
        Assert.AreEqual(2, await CountAsync<ProjectEnvironment>());
        Assert.HasCount(3, await LedgerAsync(), "The create and two environments; the refused add and change left no row.");
    }

    [TestMethod]
    [DataRow("11111111-0000-0000-0000-000000000001", "app-deca", DisplayName = "A member of Payments")]
    [DataRow("11111111-0000-0000-0000-000000000002", "app-deca", DisplayName = "A member of Billing")]
    [DataRow("11111111-0000-0000-0000-000000000003", "app-other", DisplayName = "A member of neither")]
    public async Task AMemberOfEitherProjectSeesASharedGroupsItemsAndNobodyElseDoes(string objectId, string rows)
    {
        await SeedSharedAsync();
        var member = Guid.Parse(objectId);

        var visible = await ReadAsync(AppRoles.Requester, member, q => q.ListPageAsync(new InventoryItemFilter(), new PageRequest<InventoryItemSort>(0, 50, InventoryItemSort.Name, false), TestContext.CancellationToken));
        var filtered = await ReadAsync(AppRoles.Requester, member, q => q.CountAsync(new InventoryItemFilter("deca"), TestContext.CancellationToken));

        Assert.AreEqual(rows, string.Join(';', visible.Select(r => r.Name)));
        Assert.AreEqual(rows == "app-deca" ? 1 : 0, filtered);
    }

    [TestMethod]
    [DataRow(AppRoles.Admin, "Billing;Payments")]
    [DataRow(AppRoles.Approver, "Billing;Payments")]
    [DataRow(AppRoles.BackupApprover, "Billing;Payments")]
    [DataRow(AppRoles.Requester, "")]
    [DataRow(AppRoles.Viewer, "")]
    public async Task ASharedGroupsRowsNameItsProjectsOnlyToThoseWhoSeeEveryMappedGroup(string role, string names)
    {
        await SeedSharedAsync();

        var rows = await ReadAsync(role, PaymentsMember, q => q.ListPageAsync(new InventoryItemFilter(), new PageRequest<InventoryItemSort>(0, 50, InventoryItemSort.Name, false), TestContext.CancellationToken));

        var deca = rows.Single(r => r.Name == "app-deca");
        Assert.IsNotNull(deca.Sharing, "Two projects map Deca.");
        Assert.AreEqual(names, string.Join(';', deca.Sharing.ProjectNames));
        Assert.IsFalse(deca.Sharing.MoreProjects);
        Assert.IsTrue(rows.Where(r => r.Name != "app-deca").All(r => r.Sharing is null), "Only Audit maps rg-other.");
    }

    [TestMethod]
    public async Task TheOverviewMarksASharedEnvironmentWithTheOtherProjectsOnly()
    {
        await SeedSharedAsync();

        var overview = await AdminAsync((s, ct) => s.ListAsync(ct));

        var names = overview.Projects.ToDictionary(p => p.ProjectId, p => p.Name);
        Assert.AreEqual(
            "Audit:;Billing:Payments;Payments:Billing",
            string.Join(';', overview.Environments.Select(e => $"{names[e.ProjectId]}:{string.Join(',', e.Sharing?.ProjectNames ?? [])}").Order(StringComparer.Ordinal)));
    }

    [TestMethod]
    public async Task AHundredGroupsAllSharedByTwoProjectsAllReadAsMappedAndShared()
    {
        var payments = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var billing = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "billing", "Billing"), ct));
        InventoryGroupKey[] groups = [.. Enumerable.Range(0, InventoryScan.LatestPerGroupMaxCount).Select(i => new InventoryGroupKey(Subscription, $"rg-{i:000}"))];
        await SeedEnvironmentsAsync(payments, groups);
        await SeedEnvironmentsAsync(billing, groups);

        var mapped = await InScopeAsync<IProjectEnvironmentRepository, IReadOnlyList<InventoryGroupKey>>(r => r.ListVisibleAmongAsync(InventoryScope.Mapped, groups, TestContext.CancellationToken));
        var shared = await InScopeAsync<IProjectEnvironmentRepository, IReadOnlyList<SharedGroup>>(r => r.ListSharedAmongAsync(groups, TestContext.CancellationToken));

        Assert.AreEqual(string.Join(';', groups.Select(g => g.ResourceGroup)), string.Join(';', mapped.Select(g => g.ResourceGroup)), "Each pair counts once, however many projects map it.");
        Assert.AreEqual(string.Join(';', groups.Select(g => $"{g.ResourceGroup}:Billing,Payments")), string.Join(';', shared.Select(g => $"{g.Group.ResourceGroup}:{string.Join(',', g.Projects.Select(p => p.Name))}")));
    }

    [TestMethod]
    [DataRow(6, "Alpha;Bravo;Charlie;Delta;Echo;Foxtrot", false)]
    [DataRow(7, "Alpha;Bravo;Charlie;Delta;Echo;Foxtrot", true)]
    public async Task ASharedGroupListsOneProjectMoreThanItNamesByNameAndSaysWhetherThereAreMore(int projects, string listed, bool more)
    {
        var group = await SeedSharedByAsync(projects);

        var shared = Assert.ContainsSingle(await InScopeAsync<IProjectEnvironmentRepository, IReadOnlyList<SharedGroup>>(r => r.ListSharedAmongAsync([group], TestContext.CancellationToken)));

        Assert.AreEqual(listed, string.Join(';', shared.Projects.Select(p => p.Name)));
        Assert.AreEqual(more, shared.MoreProjects);
    }

    [TestMethod]
    [DataRow(6, "Alpha", "Bravo;Charlie;Delta;Echo;Foxtrot", false, DisplayName = "Six projects, the environment's first")]
    [DataRow(6, "Foxtrot", "Alpha;Bravo;Charlie;Delta;Echo", false, DisplayName = "Six projects, the environment's last")]
    [DataRow(7, "Alpha", "Bravo;Charlie;Delta;Echo;Foxtrot", true, DisplayName = "Seven projects, the environment's first")]
    [DataRow(7, "Golf", "Alpha;Bravo;Charlie;Delta;Echo", true, DisplayName = "Seven projects, the environment's last")]
    public async Task AnEnvironmentNamesUpToFiveOtherProjectsAndSaysOthersOnlyWhenMoreExist(int projects, string own, string names, bool more)
    {
        await SeedSharedByAsync(projects);

        var overview = await AdminAsync((s, ct) => s.ListAsync(ct));

        var ownId = overview.Projects.Single(p => p.Name == own).ProjectId;
        var sharing = overview.Environments.Single(e => e.ProjectId == ownId).Sharing;
        Assert.IsNotNull(sharing);
        Assert.AreEqual(names, string.Join(';', sharing.ProjectNames));
        Assert.AreEqual(more, sharing.MoreProjects);
    }

    [TestMethod]
    [DataRow(5, false)]
    [DataRow(6, true)]
    [DataRow(7, true)]
    public async Task AnInventoryRowNamesUpToFiveProjectsAndSaysOthersOnlyWhenMoreExist(int projects, bool more)
    {
        await SeedSharedByAsync(projects);
        await InScopeAsync<PlatformDbContext>(async db =>
        {
            db.Add(InventoryItem.Create($"/subscriptions/{Subscription}/resourceGroups/Deca/providers/Microsoft.Web/sites/app-deca", Subscription, "Deca", "app-deca", "Microsoft.Web/sites", "westeurope", "{}", scanId: 1, new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero)));
            await db.SaveChangesAsync(TestContext.CancellationToken);
        });

        var row = Assert.ContainsSingle(await ReadAsync(AppRoles.Admin, Guid.NewGuid(), q => q.ListPageAsync(new InventoryItemFilter(), new PageRequest<InventoryItemSort>(0, 50, InventoryItemSort.Name, false), TestContext.CancellationToken)));

        Assert.IsNotNull(row.Sharing);
        Assert.AreEqual("Alpha;Bravo;Charlie;Delta;Echo", string.Join(';', row.Sharing.ProjectNames));
        Assert.AreEqual(more, row.Sharing.MoreProjects);
    }

    [TestMethod]
    public async Task TheSharedGroupsMigrationKeepsExistingEnvironmentsAndLeavesAGroupSeek()
    {
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync("20261206205615_GroupKeysAsciiFold", TestContext.CancellationToken));
        // Written for that schema: today's model writes columns later migrations add.
        await InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DECLARE @payments int, @billing int;
            INSERT INTO [Projects] ([CreationKey], [Key], [Name], [NameKey], [CreatedAtUtc], [CreatedByUserId], [Version])
            VALUES (NEWID(), N'payments', N'Payments', N'PAYMENTS', SYSDATETIMEOFFSET(), {_adminId}, 1);
            SET @payments = SCOPE_IDENTITY();
            INSERT INTO [Projects] ([CreationKey], [Key], [Name], [NameKey], [CreatedAtUtc], [CreatedByUserId], [Version])
            VALUES (NEWID(), N'billing', N'Billing', N'BILLING', SYSDATETIMEOFFSET(), {_adminId}, 0);
            SET @billing = SCOPE_IDENTITY();
            INSERT INTO [Environments] ([ProjectId], [CreationKey], [Name], [SubscriptionId], [ResourceGroup], [ResourceGroupKey], [CreatedAtUtc], [CreatedByUserId], [Version])
            VALUES (@payments, NEWID(), N'Production', {Subscription}, N'rg-pay', N'RG-PAY', SYSDATETIMEOFFSET(), {_adminId}, 0),
                   (@payments, NEWID(), N'Test', {Subscription}, N'rg-pay-test', N'RG-PAY-TEST', SYSDATETIMEOFFSET(), {_adminId}, 0),
                   (@billing, NEWID(), N'Production', {Subscription}, N'rg-bill', N'RG-BILL', SYSDATETIMEOFFSET(), {_adminId}, 0);
            """,
            TestContext.CancellationToken));

        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));

        Assert.AreEqual(3, await CountAsync<ProjectEnvironment>());
        Assert.AreEqual(
            "AK_Environments_Id_ProjectId(Id,ProjectId) unique; "
            + "IX_Environments_CreatedByUserId(CreatedByUserId); IX_Environments_ModifiedByUserId(ModifiedByUserId); IX_Environments_ProjectId(ProjectId); "
            + "IX_Environments_SubscriptionId_ResourceGroupKey(SubscriptionId,ResourceGroupKey); PK_Environments(Id) unique; "
            + "UX_Environments_CreationKey(CreationKey) unique; UX_Environments_ProjectId_SubscriptionId_ResourceGroupKey(ProjectId,SubscriptionId,ResourceGroupKey) unique",
            await ScalarAsync<string>("""
                SELECT STRING_AGG(CONCAT(i.[name], N'(', k.[Columns], N')', IIF(i.[is_unique] = 1, N' unique', N'')), N'; ') WITHIN GROUP (ORDER BY i.[name]) AS [Value]
                FROM sys.indexes i
                CROSS APPLY (
                    SELECT STRING_AGG(c.[name], N',') WITHIN GROUP (ORDER BY ic.[key_ordinal]) AS [Columns]
                    FROM sys.index_columns ic
                    JOIN sys.columns c ON c.[object_id] = ic.[object_id] AND c.[column_id] = ic.[column_id]
                    WHERE ic.[object_id] = i.[object_id] AND ic.[index_id] = i.[index_id] AND ic.[is_included_column] = 0) k
                WHERE i.[object_id] = OBJECT_ID(N'[dbo].[Environments]') AND i.[type] > 0
                """));
    }

    // Fail closed (docs/23 §5): an environment mapped before kinds existed counts as production until an Admin says otherwise.
    [TestMethod]
    public async Task TheEnvironmentKindsMigrationMakesEveryExistingEnvironmentAProductionOne()
    {
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync("20261207120704_ChangeRequests", TestContext.CancellationToken));
        // Written for that schema: today's model writes columns later migrations add.
        await InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DECLARE @payments int;
            INSERT INTO [Projects] ([CreationKey], [Key], [Name], [NameKey], [CreatedAtUtc], [CreatedByUserId], [Version])
            VALUES (NEWID(), N'payments', N'Payments', N'PAYMENTS', SYSDATETIMEOFFSET(), {_adminId}, 2);
            SET @payments = SCOPE_IDENTITY();
            INSERT INTO [Environments] ([ProjectId], [CreationKey], [Name], [SubscriptionId], [ResourceGroup], [ResourceGroupKey], [CreatedAtUtc], [CreatedByUserId], [Version])
            VALUES (@payments, NEWID(), N'Development', {Subscription}, N'rg-pay-dev', N'RG-PAY-DEV', SYSDATETIMEOFFSET(), {_adminId}, 0),
                   (@payments, NEWID(), N'Production', {Subscription}, N'rg-pay', N'RG-PAY', SYSDATETIMEOFFSET(), {_adminId}, 0);
            """,
            TestContext.CancellationToken));

        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));

        var overview = await AdminAsync((s, ct) => s.ListAsync(ct));
        Assert.AreEqual("Development Prod True; Production Prod True", string.Join("; ", overview.Environments.OrderBy(e => e.Name, StringComparer.Ordinal).Select(e => $"{e.Name} {e.Kind} {e.IsProduction}")));
    }

    [TestMethod]
    public async Task AnEnvironmentsKindAndProductionFlagAreSavedAndReadBack()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var testId = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 0, "Test", Subscription, "rg-pay-test", EnvironmentKind.Test, true), ct));
        var devId = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 1, "Development", Subscription, "rg-pay-dev", EnvironmentKind.Prod, true), ct));
        await AdminAsync((s, ct) => s.ChangeEnvironmentAsync(new ChangeEnvironmentCommand(Guid.NewGuid(), devId, 0, "Development", Subscription, "rg-pay-dev", EnvironmentKind.Dev, false), ct));

        var overview = await AdminAsync((s, ct) => s.ListAsync(ct));

        Assert.AreEqual(
            $"{devId} Dev False; {testId} Test True",
            string.Join("; ", overview.Environments.OrderBy(e => e.Name, StringComparer.Ordinal).Select(e => $"{e.EnvironmentId} {e.Kind} {e.IsProduction}")));
        Assert.AreEqual("Dev", await ScalarAsync<string>("SELECT [Kind] AS [Value] FROM [Environments] WHERE [Name] = N'Development'"), "The kind is stored by name.");
    }

    [TestMethod]
    public async Task TheDatabaseRefusesAProdEnvironmentThatIsNotProduction()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 0, "Production", Subscription, "rg-pay", EnvironmentKind.Prod, true), ct));

        var refused = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync("UPDATE [Environments] SET [IsProduction] = 0"));

        Assert.AreEqual(547, refused.Number);
        Assert.Contains("CK_Environments_ProdIsProduction", refused.Message);
        Assert.IsTrue(await ScalarAsync<bool>("SELECT [IsProduction] AS [Value] FROM [Environments]"));
    }

    // EF reads a kind name it doesn't know back as 0, and the default collation would take "prod" for "Prod".
    [TestMethod]
    public async Task TheDatabaseRefusesAnEnvironmentKindItDoesNotKnowOrInAnotherCase()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 0, "Production", Subscription, "rg-pay", EnvironmentKind.Prod, true), ct));

        var unknown = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync("UPDATE [Environments] SET [Kind] = N'Staging'"));
        var otherCase = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync("UPDATE [Environments] SET [Kind] = N'prod', [IsProduction] = 0"));
        foreach (var kind in Enum.GetNames<EnvironmentKind>())
        {
            await SqlAsync($"UPDATE [Environments] SET [Kind] = N'{kind}', [IsProduction] = 1");
        }

        Assert.AreEqual("547|547", $"{unknown.Number}|{otherCase.Number}");
        Assert.Contains("CK_Environments_Kind", unknown.Message);
        Assert.Contains("CK_Environments_Kind", otherCase.Message);
        Assert.AreEqual(nameof(EnvironmentKind.Other), await ScalarAsync<string>("SELECT [Kind] AS [Value] FROM [Environments]"), "Every kind the domain has is accepted.");
        Assert.AreEqual(2, await ScalarAsync<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.check_constraints WHERE [name] IN (N'CK_Environments_Kind', N'CK_Environments_ProdIsProduction') AND [definition] LIKE N'%Latin1_General_100_BIN2%'"),
            "Both checks compare the kind by code point, whatever the database's collation.");
    }

    // Production changes take two approvals (DOP-100): an edit must not change whether an open request's environment is
    // production, or move its stack to another group.
    [TestMethod]
    public async Task AnEnvironmentWithAnOpenRequestKeepsItsProductionFlagSubscriptionAndGroup()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var environmentId = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 0, "Production", Subscription, "rg-pay", EnvironmentKind.Prod, true), ct));
        await CreateRequestAsync(projectId, environmentId);
        ChangeEnvironmentCommand[] changes =
        [
            new(Guid.NewGuid(), environmentId, 0, "Production", Subscription, "rg-pay", EnvironmentKind.Dev, false),
            new(Guid.NewGuid(), environmentId, 0, "Production", Subscription, "rg-pay-2", EnvironmentKind.Prod, true),
            new(Guid.NewGuid(), environmentId, 0, "Production", OtherSubscription, "rg-pay", EnvironmentKind.Prod, true),
        ];

        var refusals = new List<string>();
        foreach (var change in changes)
        {
            var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => AdminAsync((s, ct) => s.ChangeEnvironmentAsync(change, ct)));
            refusals.Add($"{refused.Code}|{refused.Kind}");
        }

        Assert.AreEqual(string.Join(';', Enumerable.Repeat($"{ProjectErrorCodes.EnvironmentHasOpenChangeRequests}|{DomainErrorKind.Rule}", changes.Length)), string.Join(';', refusals));
        var environment = Assert.ContainsSingle((await AdminAsync((s, ct) => s.ListAsync(ct))).Environments);
        Assert.AreEqual($"Prod|True|rg-pay|{Subscription}|0", $"{environment.Kind}|{environment.IsProduction}|{environment.ResourceGroup}|{environment.SubscriptionId}|{environment.Version}");
        Assert.AreEqual(AuditEntry.EnvironmentAdded, (await LedgerAsync())[^1].Action, "A refused change is not audited.");
    }

    [TestMethod]
    public async Task AnEnvironmentWithAnOpenRequestMayBeRenamedOrMovedBetweenProductionKindsButNotMadeProduction()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var testingId = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 0, "Testing", Subscription, "rg-pay", EnvironmentKind.Test, true), ct));
        var devId = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 1, "Dev", Subscription, "rg-pay-dev", EnvironmentKind.Dev, false), ct));
        await CreateRequestAsync(projectId, testingId);
        await CreateRequestAsync(projectId, devId);

        await AdminAsync((s, ct) => s.ChangeEnvironmentAsync(new ChangeEnvironmentCommand(Guid.NewGuid(), testingId, 0, "Payments", Subscription, "rg-pay", EnvironmentKind.Prod, true), ct));
        await AdminAsync((s, ct) => s.ChangeEnvironmentAsync(new ChangeEnvironmentCommand(Guid.NewGuid(), testingId, 1, "Payments", Subscription, "RG-PAY", EnvironmentKind.Other, true), ct));
        var raised = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            AdminAsync((s, ct) => s.ChangeEnvironmentAsync(new ChangeEnvironmentCommand(Guid.NewGuid(), devId, 0, "Dev", Subscription, "rg-pay-dev", EnvironmentKind.Dev, true), ct)));

        var environments = (await AdminAsync((s, ct) => s.ListAsync(ct))).Environments;
        var testing = environments.Single(e => e.EnvironmentId == testingId);
        var dev = environments.Single(e => e.EnvironmentId == devId);
        Assert.AreEqual("Payments|Other|True|RG-PAY|2", $"{testing.Name}|{testing.Kind}|{testing.IsProduction}|{testing.ResourceGroup}|{testing.Version}");
        Assert.AreEqual($"{ProjectErrorCodes.EnvironmentHasOpenChangeRequests}|False|0", $"{raised.Code}|{dev.IsProduction}|{dev.Version}");
    }

    [TestMethod]
    public async Task AClosedRequestLetsItsEnvironmentLeaveProductionAndMove()
    {
        var projectId = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var environmentId = await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), projectId, 0, "Production", Subscription, "rg-pay", EnvironmentKind.Prod, true), ct));
        await CreateRequestAsync(projectId, environmentId, cancel: true);

        await AdminAsync((s, ct) => s.ChangeEnvironmentAsync(new ChangeEnvironmentCommand(Guid.NewGuid(), environmentId, 0, "Production", OtherSubscription, "rg-pay-2", EnvironmentKind.Dev, false), ct));

        var environment = Assert.ContainsSingle((await AdminAsync((s, ct) => s.ListAsync(ct))).Environments);
        Assert.AreEqual($"Dev|False|rg-pay-2|{OtherSubscription}", $"{environment.Kind}|{environment.IsProduction}|{environment.ResourceGroup}|{environment.SubscriptionId}");
    }

    [TestMethod]
    public async Task TheProjectListsTranslateAndComeInTheirStatedOrder()
    {
        var zeta = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "zeta", "Zeta"), ct));
        var alpha = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "alpha", "Alpha"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), alpha, 0, "Test", Subscription, "rg-configured", EnvironmentKind.Prod, true), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), alpha, 1, "Production", Subscription, "rg-elsewhere", EnvironmentKind.Prod, true), ct));
        await AdminAsync((s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), zeta, 0, Guid.Parse("77777777-7777-7777-7777-777777777777")), ct));

        var overview = await AdminAsync((s, ct) => s.ListAsync(ct));

        Assert.AreEqual("Alpha;Zeta", string.Join(';', overview.Projects.Select(p => p.Name)));
        Assert.AreEqual("Production:False;Test:False", string.Join(';', overview.Environments.Select(e => $"{e.Name}:{e.Scanned}")));
        Assert.AreEqual(zeta, Assert.ContainsSingle(overview.Members).ProjectId);
        Assert.AreEqual("rg-unmapped", Assert.ContainsSingle(overview.UnmappedGroups).ResourceGroup);
        Assert.IsFalse(overview.MoreThanListed);
    }

    [TestMethod]
    [DataRow(AppRoles.Requester, "app-a", "rg-a")]
    [DataRow(AppRoles.Approver, "app-a;app-b", "rg-a;rg-b")]
    [DataRow(AppRoles.Admin, "app-a;app-b;app-free", "rg-a;rg-b;rg-free")]
    public async Task EachRoleReadsOnlyItsScopeInSql(string role, string rows, string failedGroups)
    {
        var member = Guid.Parse("88888888-8888-8888-8888-888888888888");
        await SeedScopeAsync(member);

        var visible = await ReadAsync(role, member, q => q.ListPageAsync(new InventoryItemFilter(), new PageRequest<InventoryItemSort>(0, 50, InventoryItemSort.Name, false), TestContext.CancellationToken));
        var count = await ReadAsync(role, member, q => q.CountAsync(new InventoryItemFilter(), TestContext.CancellationToken));
        var types = await ReadAsync(role, member, q => q.ListTypesAsync(includeHidden: false, TestContext.CancellationToken));
        var failed = await ReadAsync(role, member, q => q.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken));
        var latest = await ReadAsync(role, member, q => q.GetLatestScanAsync(TestContext.CancellationToken));

        Assert.AreEqual(rows, string.Join(';', visible.Select(r => r.Name)));
        Assert.AreEqual(visible.Count, count);
        Assert.HasCount(visible.Select(r => r.Type).Distinct().Count(), types);
        Assert.AreEqual(failedGroups, string.Join(';', failed.Select(s => s.ResourceGroup)));
        Assert.AreEqual(failedGroups.Split(';')[^1], latest?.ResourceGroup, "The newest scan the user may see.");
        Assert.AreEqual(role == AppRoles.Admin ? "app-free" : "", string.Join(';', visible.Where(r => r.Unmapped).Select(r => r.Name)));
    }

    [TestMethod]
    [DataRow(AppRoles.Requester, "rg-b")]
    [DataRow(AppRoles.Viewer, "rg-free")]
    [DataRow(AppRoles.Approver, "rg-free")]
    public async Task AnOutOfScopeGroupFiltersLikeAGroupThatDoesNotExist(string role, string outOfScope)
    {
        var member = Guid.Parse("88888888-8888-8888-8888-888888888888");
        await SeedScopeAsync(member);
        var page = new PageRequest<InventoryItemSort>(0, 50, InventoryItemSort.Name, false);

        var hidden = (
            await ReadAsync(role, member, q => q.CountAsync(new InventoryItemFilter(outOfScope), TestContext.CancellationToken)),
            (await ReadAsync(role, member, q => q.ListPageAsync(new InventoryItemFilter(outOfScope), page, TestContext.CancellationToken))).Count);
        var missing = (
            await ReadAsync(role, member, q => q.CountAsync(new InventoryItemFilter("rg-nowhere"), TestContext.CancellationToken)),
            (await ReadAsync(role, member, q => q.ListPageAsync(new InventoryItemFilter("rg-nowhere"), page, TestContext.CancellationToken))).Count);

        Assert.AreEqual((0, 0), missing);
        Assert.AreEqual(missing, hidden);
    }

    [TestMethod]
    public async Task AViewerWithNoMembershipReadsNothingAndIsToldWhy()
    {
        await SeedScopeAsync(Guid.Parse("88888888-8888-8888-8888-888888888888"));
        var stranger = Guid.Parse("99999999-9999-9999-9999-999999999999");

        var count = await ReadAsync(AppRoles.Viewer, stranger, q => q.CountAsync(new InventoryItemFilter(), TestContext.CancellationToken));
        var visibility = await ReadAsync(AppRoles.Viewer, stranger, q => q.GetVisibilityAsync(TestContext.CancellationToken));

        Assert.AreEqual(0, count);
        Assert.AreEqual(new InventoryVisibilityDto(InventoryScopeKind.Member, SeesAnyEnvironment: false), visibility);
    }

    [TestMethod]
    public async Task TheVisibleConfiguredGroupsMatchIgnoringCase()
    {
        var member = Guid.Parse("88888888-8888-8888-8888-888888888888");
        await SeedScopeAsync(member);
        InventoryGroupKey[] groups = [new(Subscription, "RG-A"), new(Subscription, "rg-b"), new(Subscription, "rg-free")];

        var asMember = await InScopeAsync<IProjectEnvironmentRepository, IReadOnlyList<InventoryGroupKey>>(r => r.ListVisibleAmongAsync(InventoryScope.Member(member), groups, TestContext.CancellationToken));
        var mapped = await InScopeAsync<IProjectEnvironmentRepository, IReadOnlyList<InventoryGroupKey>>(r => r.ListVisibleAmongAsync(InventoryScope.Mapped, groups, TestContext.CancellationToken));

        Assert.AreEqual("RG-A", string.Join(';', asMember.Select(g => g.ResourceGroup)));
        Assert.AreEqual("RG-A;rg-b", string.Join(';', mapped.Select(g => g.ResourceGroup)));
    }

    [TestMethod]
    [DataRow("rg-a", "\uFF52\uFF47-\uFF41")]
    [DataRow("rg-strasse", "rg-stra\u00DFe")]
    [DataRow("prod", "prod\u0870")]
    [DataRow("rg-i", "rg-\u0131")]
    [DataRow("rg-i", "rg-\u0130")]
    [DataRow("rg-ss", "rg-\u00DF")]
    public async Task ALookAlikeGroupIsAnotherGroupToEveryScope(string mapped, string lookAlike)
    {
        var member = Guid.Parse("88888888-8888-8888-8888-888888888888");
        var project = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "project-a", "A"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), project, 0, "Production", Subscription, mapped, EnvironmentKind.Prod, true), ct));
        await AdminAsync((s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), project, 1, member), ct));
        await SeedGroupAsync(lookAlike, "app-look-alike", failed: true);

        foreach (var role in new[] { AppRoles.Requester, AppRoles.Approver })
        {
            Assert.AreEqual(0, await ReadAsync(role, member, q => q.CountAsync(new InventoryItemFilter(), TestContext.CancellationToken)), role);
            Assert.IsEmpty(await ReadAsync(role, member, q => q.ListTypesAsync(includeHidden: false, TestContext.CancellationToken)), role);
            Assert.IsEmpty(await ReadAsync(role, member, q => q.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken)), role);
            Assert.IsNull(await ReadAsync(role, member, q => q.GetLatestScanAsync(TestContext.CancellationToken)), role);
        }

        var asAdmin = await ReadAsync(AppRoles.Admin, member, q => q.ListPageAsync(new InventoryItemFilter(), new PageRequest<InventoryItemSort>(0, 50, InventoryItemSort.Name, false), TestContext.CancellationToken));
        Assert.IsTrue(Assert.ContainsSingle(asAdmin).Unmapped, "To an Admin the look-alike's row is unmapped.");
        var visible = await InScopeAsync<IProjectEnvironmentRepository, IReadOnlyList<InventoryGroupKey>>(r =>
            r.ListVisibleAmongAsync(InventoryScope.Mapped, [new InventoryGroupKey(Subscription, lookAlike)], TestContext.CancellationToken));
        Assert.IsEmpty(visible);
    }

    [TestMethod]
    [DataRow("rg-a", "\uFF52\uFF47-\uFF41")]
    [DataRow("rg-strasse", "rg-stra\u00DFe")]
    [DataRow("prod", "prod\u0870")]
    [DataRow("rg-i", "rg-\u0131")]
    [DataRow("rg-i", "rg-\u0130")]
    [DataRow("rg-ss", "rg-\u00DF")]
    public async Task ALookAlikeGroupGetsItsOwnEnvironment(string mapped, string lookAlike)
    {
        var project = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "project-a", "A"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), project, 0, "Production", Subscription, mapped, EnvironmentKind.Prod, true), ct));

        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), project, 1, "Look-alike", Subscription, lookAlike, EnvironmentKind.Prod, true), ct));

        Assert.AreEqual(2, await CountAsync<ProjectEnvironment>());
    }

    [TestMethod]
    [DataRow("rg-a", "\uFF52\uFF47-\uFF41")]
    [DataRow("rg-strasse", "rg-stra\u00DFe")]
    [DataRow("prod", "prod\u0870")]
    [DataRow("rg-i", "rg-\u0131")]
    [DataRow("rg-i", "rg-\u0130")]
    [DataRow("rg-ss", "rg-\u00DF")]
    public async Task TheSyncAndTheFilterTreatALookAlikeGroupAsAnotherGroup(string group, string lookAlike)
    {
        var groupScan = await SeedGroupAsync(group, "app-group", failed: false);
        var lookAlikeScan = await SeedGroupAsync(lookAlike, "app-look-alike", failed: false);

        var filtered = await ReadAsync(AppRoles.Admin, Guid.NewGuid(), q => q.CountAsync(new InventoryItemFilter(group), TestContext.CancellationToken));
        var newer = await InScopeAsync<IInventoryScanRepository, bool>(r => r.AnyNewerInGroupAsync(Subscription, group, groupScan, TestContext.CancellationToken));
        var latest = await InScopeAsync<IInventoryScanRepository, IReadOnlyList<int>>(r =>
            r.ListLatestInGroupsAsync([new InventoryGroupKey(Subscription, group)], s => s.Id, TestContext.CancellationToken));
        var counts = await InScopeAsync<IInventoryItemRepository, (int Total, int NotSeen)>(r => r.CountForScanAsync(Subscription, group, groupScan + 100, TestContext.CancellationToken));
        var deleted = await InScopeAsync<IInventoryItemRepository, int>(r => r.DeleteGroupAsync(Subscription, group, TestContext.CancellationToken));

        Assert.AreEqual(1, filtered);
        Assert.IsFalse(newer, $"Scan {lookAlikeScan} is the look-alike's, not a newer scan of {group}.");
        Assert.AreEqual(groupScan, Assert.ContainsSingle(latest));
        Assert.AreEqual((1, 1), counts);
        Assert.AreEqual(1, deleted);
        Assert.AreEqual(1, await CountAsync<InventoryItem>(), "The look-alike's row stays.");
    }

    [TestMethod]
    public async Task TheMigrationBackfillGivesEveryKeyCSharpGives()
    {
        string[] names = ["rg-\u0131", "rg-i", "rg-\u0130", "rg-\u00DF", "rg-\u10D0\u10E0\u10E1", "rg-\u00C4", "rg-\u00E4", "Rg-Mixed_01.(x)"];
        var minute = 0;
        foreach (var name in names)
        {
            await SeedGroupAsync(name, $"app-{++minute}", failed: false);
        }

        var written = await KeysAsync();
        await SqlAsync("UPDATE [InventoryItems] SET [ResourceGroupKey] = N'';");
        await SqlAsync(BackfillStatement);
        var backfilled = await KeysAsync();

        Assert.AreEqual(string.Join(";", names.Select(ResourceGroupNames.KeyOf)), written, "C# wrote these keys.");
        Assert.AreEqual(written, backfilled, "The migration's backfill must give each row the key C# gives it.");
    }

    // The statement the migration runs for the rows whose keys an earlier rule wrote.
    private static readonly string BackfillStatement = Infrastructure.Persistence.Migrations.GroupKeysAsciiFold.Backfill("InventoryItems");

    private Task<string> KeysAsync() =>
        InScopeAsync<PlatformDbContext, string>(async db => string.Join(";", await db.Set<InventoryItem>().OrderBy(i => i.Id).Select(i => i.ResourceGroupKey).ToListAsync(TestContext.CancellationToken)));

    // One row and one scan (failed or completed) in the group; returns the scan's id.
    private async Task<int> SeedGroupAsync(string group, string name, bool failed) =>
        await InScopeAsync<PlatformDbContext, int>(async db =>
        {
            var at = new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
            var scan = InventoryScan.Start(Subscription, group, at);
            if (failed)
            {
                scan.Fail(0, InventoryScan.ScanErrorCode, at);
            }

            db.Add(scan);
            await db.SaveChangesAsync(TestContext.CancellationToken);
            db.Add(InventoryItem.Create($"/subscriptions/{Subscription}/resourceGroups/{group}/providers/Microsoft.Web/sites/{name}", Subscription, group, name, "Microsoft.Web/sites", "westeurope", "{}", scan.Id, at));
            await db.SaveChangesAsync(TestContext.CancellationToken);
            return scan.Id;
        });

    // rg-a in project A with the member, rg-b in project B, rg-free in no project; each group's scan failed, rg-free's last.
    private async Task SeedScopeAsync(Guid member)
    {
        var a = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "project-a", "A"), ct));
        var b = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "project-b", "B"), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), a, 0, "Production", Subscription, "rg-a", EnvironmentKind.Prod, true), ct));
        await AdminAsync((s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), a, 1, member), ct));
        await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), b, 0, "Production", Subscription, "RG-B", EnvironmentKind.Prod, true), ct));
        await InScopeAsync<PlatformDbContext>(async db =>
        {
            var at = new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
            var minute = 0;
            foreach (var (name, type, group) in new[] { ("app-a", "Microsoft.Web/sites", "rg-a"), ("app-b", "Microsoft.KeyVault/vaults", "rg-b"), ("app-free", "Microsoft.Storage/storageAccounts", "rg-free") })
            {
                db.Add(InventoryItem.Create($"/subscriptions/{Subscription}/resourceGroups/{group}/providers/{type}/{name}", Subscription, group, name, type, "westeurope", "{}", scanId: 1, at));
                var scan = InventoryScan.Start(Subscription, group, at.AddMinutes(++minute));
                scan.Fail(0, InventoryScan.ScanErrorCode, at.AddMinutes(minute));
                db.Add(scan);
            }

            await db.SaveChangesAsync(TestContext.CancellationToken);
        });
    }

    // Payments and Billing both map Deca, each with a member of its own; Audit maps rg-other, with a member of neither.
    private async Task SeedSharedAsync()
    {
        var payments = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "payments", "Payments"), ct));
        var billing = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "billing", "Billing"), ct));
        var audit = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), "audit", "Audit"), ct));
        foreach (var (project, group, member) in new[] { (payments, "Deca", PaymentsMember), (billing, "DECA", BillingMember), (audit, "rg-other", AuditMember) })
        {
            await AdminAsync((s, ct) => s.AddEnvironmentAsync(new AddEnvironmentCommand(Guid.NewGuid(), project, 0, "Production", Subscription, group, EnvironmentKind.Prod, true), ct));
            await AdminAsync((s, ct) => s.AddMemberAsync(new AddMemberCommand(Guid.NewGuid(), project, 1, member), ct));
        }

        await InScopeAsync<PlatformDbContext>(async db =>
        {
            var at = new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
            foreach (var (name, group) in new[] { ("app-deca", "Deca"), ("app-other", "rg-other") })
            {
                db.Add(InventoryItem.Create($"/subscriptions/{Subscription}/resourceGroups/{group}/providers/Microsoft.Web/sites/{name}", Subscription, group, name, "Microsoft.Web/sites", "westeurope", "{}", scanId: 1, at));
            }

            await db.SaveChangesAsync(TestContext.CancellationToken);
        });
    }

    // Created last to first so ids run against name order: the lists must order by name, not by id.
    private async Task<InventoryGroupKey> SeedSharedByAsync(int projects)
    {
        var group = new InventoryGroupKey(Subscription, "Deca");
        foreach (var name in SharingNames.Take(projects).Reverse())
        {
            var project = await AdminAsync((s, ct) => s.CreateProjectAsync(new CreateProjectCommand(Guid.NewGuid(), name.ToLowerInvariant(), name), ct));
            await SeedEnvironmentsAsync(project, [group]);
        }

        return group;
    }

    // Straight through the repositories: the service would take one transaction and one Entra check per environment.
    private async Task SeedEnvironmentsAsync(int projectId, IEnumerable<InventoryGroupKey> groups)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_adminId, AppRoles.Admin, Guid.NewGuid());
        var project = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetForUpdateAsync(projectId, TestContext.CancellationToken))!;
        var environments = scope.ServiceProvider.GetRequiredService<IProjectEnvironmentRepository>();
        foreach (var group in groups)
        {
            environments.Add(project.AddEnvironment(project.Version, Guid.NewGuid(), group.ResourceGroup, group.SubscriptionId, group.ResourceGroup, EnvironmentKind.Prod, true));
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
    }

    private async Task<TResult> ReadAsync<TResult>(string role, Guid objectId, Func<InventoryQueries, Task<TResult>> read)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_adminId, role, objectId);
        return await read(scope.ServiceProvider.GetRequiredService<InventoryQueries>());
    }

    private async Task AdminAsync(Func<ProjectAdministration, CancellationToken, Task> change)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_adminId, AppRoles.Admin, Guid.NewGuid());
        await change(scope.ServiceProvider.GetRequiredService<ProjectAdministration>(), TestContext.CancellationToken);
    }

    private async Task<TResult> AdminAsync<TResult>(Func<ProjectAdministration, CancellationToken, Task<TResult>> change)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_adminId, AppRoles.Admin, Guid.NewGuid());
        return await change(scope.ServiceProvider.GetRequiredService<ProjectAdministration>(), TestContext.CancellationToken);
    }

    private Task<int> CountAsync<TEntity>()
        where TEntity : class =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<TEntity>().CountAsync(TestContext.CancellationToken));

    private Task<List<AuditEntry>> LedgerAsync() =>
        InScopeAsync<PlatformDbContext, List<AuditEntry>>(db => db.Set<AuditEntry>().OrderBy(a => a.Id).ToListAsync(TestContext.CancellationToken));

    private Task<T> ScalarAsync<T>(string sql) =>
        InScopeAsync<PlatformDbContext, T>(db => db.Database.SqlQueryRaw<T>(sql).SingleAsync(TestContext.CancellationToken));

    private async Task WaitUntilBlockedByAsync(string connectionString, int blockingSession)
    {
        await using var watcher = new SqlConnection(connectionString);
        await watcher.OpenAsync(TestContext.CancellationToken);
        for (var attempt = 0; attempt < 200; attempt++)
        {
            await using var blocked = new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id = @session;", watcher);
            blocked.Parameters.AddWithValue("@session", blockingSession);
            if (Convert.ToInt32(await blocked.ExecuteScalarAsync(TestContext.CancellationToken), CultureInfo.InvariantCulture) > 0)
            {
                return;
            }

            await Task.Delay(50, TestContext.CancellationToken);
        }

        Assert.Fail("The create never waited on the other save: it didn't reach its insert.");
    }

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

    private async Task CreateRequestAsync(int projectId, int environmentId, bool cancel = false)
    {
        await using var scope = _services!.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeUser>().SignIn(_adminId, AppRoles.Admin, Guid.NewGuid());
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetForUpdateAsync(projectId, TestContext.CancellationToken);
        var request = ChangeRequest.Create(Guid.NewGuid(), project!, environmentId, "storage-private", "data01", _adminId);
        if (cancel)
        {
            request.Cancel(request.Version);
        }

        scope.ServiceProvider.GetRequiredService<IChangeRequestRepository>().Add(request);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
    }

    // Another session commits a request in the environment right after the removal checked for one.
    private sealed class RequestCreatedAfterTheCheck(IChangeRequestRepository inner, Func<Task> createRequest) : IChangeRequestRepository
    {
        public void Add(ChangeRequest request) => inner.Add(request);

        public Task<ChangeRequest?> GetForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) => inner.GetForUpdateAsync(changeRequestId, cancellationToken);

        public Task<ChangeRequest?> GetForUpdateWithVersionsAsync(int changeRequestId, CancellationToken cancellationToken) =>
            inner.GetForUpdateWithVersionsAsync(changeRequestId, cancellationToken);

        public Task<ChangeRequest?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
            inner.GetForUpdateByCreationKeyAsync(creationKey, cancellationToken);

        public Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetAsync(changeRequestId, selector, cancellationToken);

        public Task<TResult?> GetVisibleAsync<TResult>(int changeRequestId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetVisibleAsync(changeRequestId, scope, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListVisibleAmongAsync<TResult>(IReadOnlyCollection<int> changeRequestIds, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListVisibleAmongAsync(changeRequestIds, scope, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListRequestedByAsync<TResult>(int requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListRequestedByAsync(requesterUserId, scope, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListAwaitingDecisionAsync<TResult>(int approverUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListAwaitingDecisionAsync(approverUserId, scope, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListInStatusAsync<TResult>(ChangeRequestStatus status, int? requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListInStatusAsync(status, requesterUserId, scope, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListInStatusByLastChangeAsync<TResult>(ChangeRequestStatus status, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListInStatusByLastChangeAsync(status, scope, selector, cancellationToken);

        public Task<bool> AnyOpenOnStackAsync(int environmentId, string stackKey, CancellationToken cancellationToken) => inner.AnyOpenOnStackAsync(environmentId, stackKey, cancellationToken);

        public Task<bool> AnyRunOnStackAfterAsync(int environmentId, string stackKey, int exceptChangeRequestId, DateTimeOffset afterUtc, CancellationToken cancellationToken) =>
            inner.AnyRunOnStackAfterAsync(environmentId, stackKey, exceptChangeRequestId, afterUtc, cancellationToken);

        public Task<ChangeRequest?> GetForUpdateWithRunsAsync(int changeRequestId, CancellationToken cancellationToken) => inner.GetForUpdateWithRunsAsync(changeRequestId, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListByProjectAsync(projectId, selector, cancellationToken);

        public Task<bool> AnyOpenInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) => inner.AnyOpenInEnvironmentAsync(environmentId, cancellationToken);

        public async Task<bool> AnyInEnvironmentAsync(int environmentId, CancellationToken cancellationToken)
        {
            var any = await inner.AnyInEnvironmentAsync(environmentId, cancellationToken);
            await createRequest();
            return any;
        }
    }

    private sealed class NoScans : IInventorySyncTrigger
    {
        public void RequestScan() => throw new NotSupportedException("These tests never scan.");
    }

    // Registration runs with no user, as sign-in does; every other operation as the user signed in here.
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
