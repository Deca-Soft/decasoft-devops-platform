using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Settings;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Settings;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: the audit ledger's rows can't be deleted between tests.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class PlatformSettingStorageTests
{
    private const string PreviousMigration = "20261208214829_AgentToolResultsMessage";
    private const string ThisMigration = "PlatformSettings";
    private const string Reason = "Raised after the first month's real numbers.";

    private static readonly DateTimeOffset Now = new(2027, 12, 8, 9, 0, 0, TimeSpan.Zero);

    // Defined here only: DOP-206 adds no production setting.
    private static readonly SettingDefinition<int> Limit = new("test.limit", 10);

    private readonly LostCommitAnswer _commits = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly TestCurrentUser _user = new() { Roles = [AppRoles.Admin] };
    private ServiceProvider? _services;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public void CreateServices()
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
        services.AddSingleton<TimeProvider>(_time);
        services.AddScoped<ICurrentUser>(_ => _user);
        // The Entra check is off, as in Development: these tests are about the SQL, the check has its own tests.
        services.AddSingleton<IEntraDirectory>(new WebTests.EntitledEntraDirectory());
        services.AddSingleton(new EntraCheckSettings(Application: null));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [TestCleanup]
    public async Task DropDatabaseAsync()
    {
        if (_services is null)
        {
            return;
        }

        await InScopeAsync<PlatformDbContext>(db => db.Database.EnsureDeletedAsync());
        await _services.DisposeAsync();
    }

    [TestMethod]
    public async Task ASettingChangeKeepsTheEarlierValueInTheHistoryTable()
    {
        await MigrateAsync();
        await SignInAdminAsync();
        await ChangeAsync(20, expectedVersion: 0);
        _time.Advance(TimeSpan.FromMinutes(5));

        await ChangeAsync(30, expectedVersion: 1);

        Assert.AreEqual("1:20", await ScalarAsync<string>("SELECT STRING_AGG(CONCAT([Version], ':', [ValueJson]), ';') AS [Value] FROM [PlatformSettingsHistory]"));
        Assert.AreEqual("2:30", await ScalarAsync<string>("SELECT CONCAT([Version], ':', [ValueJson]) AS [Value] FROM [PlatformSettings]"));
    }

    [TestMethod]
    public async Task TheValueInForceAtAPastMomentIsReadFromTheRowAndItsHistoryTable()
    {
        await MigrateAsync();
        await SignInAdminAsync();
        var beforeAnyChange = _time.GetUtcNow();
        _time.Advance(TimeSpan.FromMinutes(1));
        await ChangeAsync(20, expectedVersion: 0);
        _time.Advance(TimeSpan.FromMinutes(1));
        var betweenChanges = _time.GetUtcNow();
        _time.Advance(TimeSpan.FromMinutes(1));
        await ChangeAsync(30, expectedVersion: 1);
        var afterBoth = _time.GetUtcNow();

        var read = new List<int>();
        foreach (var createdAtUtc in new[] { beforeAnyChange, betweenChanges, afterBoth })
        {
            read.Add(await InScopeAsync<SettingStore, int>(s => s.ReadInForceAtAsync(Limit, createdAtUtc, TestContext.CancellationToken)));
        }

        Assert.AreEqual("10,20,30", string.Join(",", read));
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [PlatformSettingsHistory]"), "The value between the changes came from the history table.");
    }

    // FOR SYSTEM_TIME leaves out a history row whose period has no length (learn.microsoft.com/sql/relational-databases/tables/temporal/overview
    // "How do I query temporal data?"): two changes within one tick of the server's clock, or one transaction, make one.
    [TestMethod]
    public async Task AValueWhosePeriodInTheHistoryTableHasNoLengthIsStillReadAsInForce()
    {
        await MigrateAsync();
        await SignInAdminAsync();
        await ChangeAsync(20, expectedVersion: 0);
        var second = Now.AddMinutes(2);
        var third = Now.AddMinutes(4);
        await SqlAsync(
            "BEGIN TRANSACTION; "
            + $"UPDATE [PlatformSettings] SET [ValueJson] = N'25', [Version] = 2, [ChangedAtUtc] = '{second:O}'; "
            + $"UPDATE [PlatformSettings] SET [ValueJson] = N'30', [Version] = 3, [ChangedAtUtc] = '{third:O}'; "
            + "COMMIT;");

        var read = await InScopeAsync<SettingStore, int>(s => s.ReadInForceAtAsync(Limit, Now.AddMinutes(3), TestContext.CancellationToken));

        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [PlatformSettingsHistory] WHERE [Version] = 2 AND [PeriodStart] = [PeriodEnd]"), "The row the test needs.");
        Assert.AreEqual(25, read);
    }

    [TestMethod]
    public async Task ASettingReadsFromItsRowWithItsVersionAndWhenItChanged()
    {
        await MigrateAsync();
        await SignInAdminAsync();
        var before = await InScopeAsync<PlatformSettings, SettingDto<int>>(s => s.GetAsync(Limit, TestContext.CancellationToken));

        await ChangeAsync(20, expectedVersion: 0);

        Assert.AreEqual(new SettingDto<int>(10, 0, null), before);
        Assert.AreEqual(new SettingDto<int>(20, 1, Now), await InScopeAsync<PlatformSettings, SettingDto<int>>(s => s.GetAsync(Limit, TestContext.CancellationToken)));
    }

    [TestMethod]
    public async Task AChangeOfAnExistingSettingWhoseCommitAnswerWasLostIsWrittenAndAuditedOnce()
    {
        await MigrateAsync();
        await SignInAdminAsync();
        await ChangeAsync(20, expectedVersion: 0);

        _commits.LoseNextAnswer();
        var outcome = await ChangeAsync(30, expectedVersion: 1);

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual(SettingWriteOutcome.AlreadyWritten, outcome);
        Assert.AreEqual("2:30", await ScalarAsync<string>("SELECT CONCAT([Version], ':', [ValueJson]) AS [Value] FROM [PlatformSettings]"));
        Assert.AreEqual("1:20", await ScalarAsync<string>("SELECT STRING_AGG(CONCAT([Version], ':', [ValueJson]), ';') AS [Value] FROM [PlatformSettingsHistory]"));
        Assert.AreEqual($"{AuditEntry.SettingChanged},{AuditEntry.SettingChanged}", await LedgerAsync());
    }

    [TestMethod]
    public async Task AChangeWhoseCommitAnswerWasLostIsWrittenAndAuditedOnce()
    {
        await MigrateAsync();
        await SignInAdminAsync();

        _commits.LoseNextAnswer();
        var outcome = await ChangeAsync(20, expectedVersion: 0);

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual(SettingWriteOutcome.AlreadyWritten, outcome);
        Assert.AreEqual("1:20", await ScalarAsync<string>("SELECT CONCAT([Version], ':', [ValueJson]) AS [Value] FROM [PlatformSettings]"));
        Assert.AreEqual(0, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [PlatformSettingsHistory]"));
        Assert.AreEqual(AuditEntry.SettingChanged, await LedgerAsync());
    }

    [TestMethod]
    public async Task TwoFirstChangesAtOnceLeaveOneRowAndOneAuditEntryAndTheOtherIsAConflict()
    {
        await MigrateAsync();
        await SignInAdminAsync();

        int[] values = [20, 30];
        var changes = await Task.WhenAll(values.Select(value => Task.Run(async () =>
        {
            try
            {
                await ChangeAsync(value, expectedVersion: 0);
                return "written";
            }
            catch (DomainException refused)
            {
                return refused.Code;
            }
        })));

        Assert.AreEqual($"{SettingErrorCodes.VersionConflict}|written", string.Join("|", changes.Order(StringComparer.Ordinal)));
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT [Version] AS [Value] FROM [PlatformSettings]"));
        Assert.AreEqual(AuditEntry.SettingChanged, await LedgerAsync());
    }

    [TestMethod]
    public async Task TheMigrationComesDownAndGoesUpAgain()
    {
        await MigrateAsync();

        await MigrateAsync(PreviousMigration);
        var down = await SettingTablesAsync();
        await MigrateAsync();

        Assert.AreEqual(string.Empty, down);
        Assert.AreEqual("PlatformSettings:2;PlatformSettingsHistory:1", await SettingTablesAsync());
    }

    // A generated script compiles each migration as one batch, and sqlcmd runs it with QUOTED_IDENTIFIER off (DOP-150).
    [TestMethod]
    public async Task TheMigrationAppliesAsASqlScriptToADatabaseWithRows()
    {
        await MigrateAsync(PreviousMigration);
        var admin = await RegisterAsync();
        await SqlAsync($"INSERT INTO [AuditEntries] ([CreationKey], [Action], [ActorUserId], [OccurredAtUtc], [Subject], [SubjectId], [ChangeJson]) VALUES (NEWID(), N'project.created', {admin}, SYSUTCDATETIME(), N'Project', 3, N'[]');");
        var before = await LedgerJsonAsync();
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(PreviousMigration, ThisMigration)));

        await InScopeAsync<PlatformDbContext>(db => MigrationScript.RunAsSqlcmdAsync(db.Database.GetConnectionString()!, script, TestContext.CancellationToken));

        Assert.AreEqual(before, await LedgerJsonAsync());
        Assert.IsTrue(
            (await InScopeAsync<PlatformDbContext, IEnumerable<string>>(db => db.Database.GetAppliedMigrationsAsync(TestContext.CancellationToken))).Last().EndsWith($"_{ThisMigration}", StringComparison.Ordinal),
            "The script recorded the migration as applied.");
        Assert.AreEqual("PlatformSettings:2;PlatformSettingsHistory:1", await SettingTablesAsync(), "A system-versioned table and its history table.");
        _user.UserId = admin;

        // The model writes every ledger column, so the later migrations come first; the tables the script made stay.
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));
        await ChangeAsync(20, expectedVersion: 0);
        Assert.AreEqual($"{AuditEntry.ProjectCreated},{AuditEntry.SettingChanged}", await LedgerAsync());
    }

    // Verified first, as the Settings page does (DOP-170): the service refuses a change without it.
    private async Task<SettingWriteOutcome> ChangeAsync(int value, int expectedVersion)
    {
        await using var scope = _services!.CreateAsyncScope();
        var command = new ChangeSettingCommand<int>(Limit, Guid.NewGuid(), expectedVersion, value, Reason);
        scope.ServiceProvider.GetRequiredService<TestStepUpEvidence>().VerifyFor(AppAction.ChangePlatformSettings, PlatformSettings.StepUpFor(command), _time.GetUtcNow());
        return await scope.ServiceProvider.GetRequiredService<PlatformSettings>().ChangeAsync(command, TestContext.CancellationToken);
    }

    private async Task SignInAdminAsync() => _user.UserId = await RegisterAsync();

    private Task<int> RegisterAsync() =>
        InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

    private Task<string> LedgerAsync() =>
        ScalarAsync<string>("SELECT ISNULL(STRING_AGG([Action], ',') WITHIN GROUP (ORDER BY [Id]), N'') AS [Value] FROM [AuditEntries]");

    private Task<string> LedgerJsonAsync() =>
        ScalarAsync<string>("SELECT (SELECT * FROM [AuditEntries] ORDER BY [Id] FOR JSON PATH, INCLUDE_NULL_VALUES) AS [Value]");

    // temporal_type 2 is a system-versioned table, 1 its history table.
    private Task<string> SettingTablesAsync() =>
        ScalarAsync<string>("SELECT ISNULL(STRING_AGG(CONCAT([name], ':', [temporal_type]), ';') WITHIN GROUP (ORDER BY [name]), N'') AS [Value] FROM sys.tables WHERE [name] LIKE N'PlatformSettings%'");

    private Task MigrateAsync(string? target = null) =>
        InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(target, TestContext.CancellationToken));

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
}
