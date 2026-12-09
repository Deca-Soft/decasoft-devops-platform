using System.Globalization;
using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The ReviewStorage migration (DOP-164, docs/23 §4.4 "Storage"): six insert-only review tables and the daily cap's counter.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class ReviewStorageTests
{
    private const string PreviousMigration = "20261209023819_AgentChatDrafts";
    private const string ThisMigration = "ReviewStorage";
    private const string RuntimeRole = "devopsapp_runtime";
    private const string Probe = "review_probe";
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const int PermissionDenied = 229;
    private const int DuplicateKey = 2601;
    private const int CheckConstraintViolation = 547;
    private const string ProcedureMentionsReviewChains =
        "SELECT CASE WHEN OBJECT_DEFINITION(OBJECT_ID(N'dbo.DeleteExpiredConversation')) LIKE N'%ReviewChains%' THEN 1 ELSE 0 END AS [Value]";

    private static readonly string[] InsertOnlyTables =
        ["ReviewChains", "ReviewStepStarts", "ReviewStepOutcomes", "ReviewFindings", "ReviewFindingAnswers", "ReviewInformationalAcks"];

    // A column each table can set to itself: an IDENTITY column can't be updated at all, whoever asks.
    private static readonly Dictionary<string, string> UpdatableColumns = new(StringComparer.Ordinal)
    {
        ["ReviewChains"] = "Run",
        ["ReviewStepStarts"] = "TurnId",
        ["ReviewStepOutcomes"] = "CutCount",
        ["ReviewFindings"] = "Field",
        ["ReviewFindingAnswers"] = "Reason",
        ["ReviewInformationalAcks"] = "AcknowledgedAtUtc",
    };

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
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<ICurrentUser>(_ => new TestCurrentUser());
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

        await InScopeAsync<PlatformDbContext>(db => db.Database.EnsureDeletedAsync(TestContext.CancellationToken));
        await _services.DisposeAsync();
    }

    // A generated script compiles each migration as one batch, and sqlcmd runs it with QUOTED_IDENTIFIER off (DOP-150).
    [TestMethod]
    public async Task TheMigrationAppliesAsASqlScriptToADatabaseWithARequest()
    {
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(PreviousMigration, TestContext.CancellationToken));
        var owner = await RegisterAsync();
        var request = await SeedChangeRequestAsync(owner);
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(PreviousMigration, ThisMigration)));

        await InScopeAsync<PlatformDbContext>(db => MigrationScript.RunAsSqlcmdAsync(db.Database.GetConnectionString()!, script, TestContext.CancellationToken));

        Assert.AreEqual(
            "ReviewChainStarts,ReviewChains,ReviewFindingAnswers,ReviewFindings,ReviewInformationalAcks,ReviewStepOutcomes,ReviewStepStarts",
            await ScalarAsync<string>("SELECT STRING_AGG([name] COLLATE Latin1_General_100_BIN2, ',') WITHIN GROUP (ORDER BY [name] COLLATE Latin1_General_100_BIN2) AS [Value] FROM sys.tables WHERE [name] LIKE N'Review%'"));
        await SqlAsync(ChainSql(request, owner, run: 1));
        Assert.AreEqual(0, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM sys.check_constraints WHERE [name] LIKE N'CK[_]Review%' AND ([is_not_trusted] = 1 OR [is_disabled] = 1)"));
    }

    [TestMethod]
    public async Task TheRetentionMigrationAppliesAsASqlScriptAndComesDownToTheProcedureWithoutReviewDeletes()
    {
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync("20261209030449_ReviewStorage", TestContext.CancellationToken));
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript("20261209030449_ReviewStorage", "ReviewRetention")));

        await InScopeAsync<PlatformDbContext>(db => MigrationScript.RunAsSqlcmdAsync(db.Database.GetConnectionString()!, script, TestContext.CancellationToken));
        var up = await ScalarAsync<int>(ProcedureMentionsReviewChains);
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync("20261209030449_ReviewStorage", TestContext.CancellationToken));

        Assert.AreEqual("1|0", $"{up}|{await ScalarAsync<int>(ProcedureMentionsReviewChains)}");
    }

    [TestMethod]
    public async Task TheMigrationComesDownAndGoesUpAgainOnlyWhileNoChainExists()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        await SeedChainAsync(owner);

        var refused = await Assert.ThrowsExactlyAsync<SqlException>(() => InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(PreviousMigration, TestContext.CancellationToken)));
        Assert.AreEqual(50000, refused.Number);
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [ReviewChains]"), "Nothing of the migration came down.");

        await SqlAsync("DELETE FROM [ReviewChains];");
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(PreviousMigration, TestContext.CancellationToken));
        Assert.AreEqual(0, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM sys.tables WHERE [name] LIKE N'Review%'"));
        await MigrateAsync();
        Assert.AreEqual(7, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM sys.tables WHERE [name] LIKE N'Review%'"));
    }

    [TestMethod]
    public async Task TheAuditColumnsMigrationComesDownAndGoesUpAgainOnlyWhileNoEntryHoldsAReviewColumn()
    {
        const string ReviewColumns = "SELECT COUNT(*) AS [Value] FROM sys.columns WHERE [object_id] = OBJECT_ID(N'AuditEntries') AND [name] IN (N'ReviewChainId', N'ReviewStep', N'ReviewFindingId', N'ReviewOutcome')";
        await MigrateAsync();
        var owner = await RegisterAsync();

        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync("20261209031244_ReviewRetention", TestContext.CancellationToken));
        var down = await ScalarAsync<int>(ReviewColumns);
        await MigrateAsync();
        var up = await ScalarAsync<int>(ReviewColumns);
        await SqlAsync($"INSERT INTO [AuditEntries] ([CreationKey], [Action], [ActorUserId], [OccurredAtUtc], [ReviewChainId], [ReviewStep]) VALUES (NEWID(), N'agent.submit_check', {owner}, SYSUTCDATETIME(), 1, 0);");
        var refused = await Assert.ThrowsExactlyAsync<SqlException>(() => InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync("20261209031244_ReviewRetention", TestContext.CancellationToken)));

        Assert.AreEqual("0|4|50000", $"{down}|{up}|{refused.Number}");
        Assert.AreEqual(4, await ScalarAsync<int>(ReviewColumns), "Nothing of the migration came down.");
    }

    [TestMethod]
    [DataRow("UX_ReviewChains_ChangeRequestId_RequestVersion_Side_Run")]
    [DataRow("UX_ReviewStepStarts_ChainId_Step")]
    [DataRow("UX_ReviewStepOutcomes_ChainId_Step")]
    [DataRow("UX_ReviewFindingAnswers_FindingId")]
    [DataRow("UX_ReviewInformationalAcks_ChainId")]
    [DataRow("UX_ReviewChainStarts_UserId_Day")]
    public async Task EachUniqueKeyRefusesASecondRow(string index)
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var chain = await SeedChainAsync(owner);
        var finding = await RawScalarAsync($"{FindingSql(chain)} SELECT CAST(SCOPE_IDENTITY() AS int);", asProbe: false);
        var statement = index switch
        {
            "UX_ReviewChains_ChangeRequestId_RequestVersion_Side_Run" => $"INSERT INTO [ReviewChains] ([CreationKey], [ChangeRequestId], [RequestVersion], [Side], [Run], [StartedByUserId], [CreatedAtUtc]) SELECT NEWID(), [ChangeRequestId], 1, N'Requester', 1, {owner}, SYSUTCDATETIME() FROM [ReviewChains] WHERE [Id] = {chain};",
            "UX_ReviewStepStarts_ChainId_Step" => StepStartSql(chain),
            "UX_ReviewStepOutcomes_ChainId_Step" => OutcomeSql(chain, step: 0),
            "UX_ReviewFindingAnswers_FindingId" => AnswerSql(finding, owner),
            "UX_ReviewInformationalAcks_ChainId" => AckSql(chain, owner),
            _ => ChainStartSql(owner),
        };
        if (!index.StartsWith("UX_ReviewChains_", StringComparison.Ordinal))
        {
            await SqlAsync(statement);
        }

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(statement));

        Assert.AreEqual(DuplicateKey, error.Number);
        Assert.Contains(index, error.Message);
    }

    [TestMethod]
    [DataRow("INSERT INTO [ReviewStepOutcomes] ([ChainId], [Step], [Outcome], [RefusedFindingCount], [CutCount], [CompletedAtUtc]) VALUES ({0}, 4, N'Ran', 0, 0, SYSUTCDATETIME());")]
    [DataRow("INSERT INTO [ReviewStepOutcomes] ([ChainId], [Step], [Outcome], [RefusedFindingCount], [CutCount], [CompletedAtUtc]) VALUES ({0}, 1, N'ran', 0, 0, SYSUTCDATETIME());")]
    [DataRow("INSERT INTO [ReviewFindings] ([ChainId], [Step], [Code], [Tier], [Field], [SubjectSha256], [EvidenceRefsJson]) VALUES ({0}, 1, 'report_nothing', N'MustAnswer', N'owner', HASHBYTES('SHA2_256', N'x'), N'[]');")]
    [DataRow("INSERT INTO [ReviewFindingAnswers] ([FindingId], [UserId], [Kind], [AnsweredAtUtc]) SELECT [Id], {1}, N'Reason', SYSUTCDATETIME() FROM [ReviewFindings] WHERE [ChainId] = {0};")]
    [DataRow("INSERT INTO [ReviewStepStarts] ([ChainId], [Step], [ReviewerRole], [TurnId], [InputSha256], [StartedAtUtc]) VALUES ({0}, 0, 'Requester1', 1, HASHBYTES('SHA2_256', N'x'), SYSUTCDATETIME());")]
    public async Task ACheckRefusesARowOutsideTheClosedLists(string statement)
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var chain = await SeedChainAsync(owner);
        await SqlAsync(FindingSql(chain));

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(string.Format(CultureInfo.InvariantCulture, statement, chain, owner)));

        Assert.AreEqual(CheckConstraintViolation, error.Number);
    }

    [TestMethod]
    public async Task AsTheRuntimeRoleUpdateAndDeleteAreRefusedOnEachReviewTable()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        await SeedEveryTableAsync(owner);
        await CreateProbeAsync();
        var refused = new List<string>();

        foreach (var table in InsertOnlyTables)
        {
            foreach (var statement in new[] { $"UPDATE [{table}] SET [{UpdatableColumns[table]}] = [{UpdatableColumns[table]}]", $"DELETE FROM [{table}]" })
            {
                var error = await Assert.ThrowsExactlyAsync<SqlException>(() => AsProbeAsync(statement));
                refused.Add($"{table}:{statement.Split(' ')[0]}:{error.Number}");
            }
        }

        var counterDelete = await Assert.ThrowsExactlyAsync<SqlException>(() => AsProbeAsync("DELETE FROM [ReviewChainStarts]"));
        refused.Add($"ReviewChainStarts:DELETE:{counterDelete.Number}");

        CollectionAssert.AreEqual(
            InsertOnlyTables.SelectMany(t => new[] { $"{t}:UPDATE:{PermissionDenied}", $"{t}:DELETE:{PermissionDenied}" }).Append($"ReviewChainStarts:DELETE:{PermissionDenied}").ToArray(),
            refused.ToArray());
    }

    [TestMethod]
    public async Task AsTheRuntimeRoleInsertAndSelectSucceedOnEachReviewTableAndTheCounterTakesItsConditionalUpdate()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var chain = await SeedChainAsync(owner);
        await CreateProbeAsync();

        await AsProbeAsync(StepStartSql(chain));
        await AsProbeAsync(OutcomeSql(chain, step: 0));
        await AsProbeAsync(FindingSql(chain));
        await AsProbeAsync($"INSERT INTO [ReviewFindingAnswers] ([FindingId], [UserId], [Kind], [Reason], [AnsweredAtUtc]) SELECT [Id], {owner}, N'Reason', N'The plan I named.', SYSUTCDATETIME() FROM [ReviewFindings] WHERE [ChainId] = {chain}");
        await AsProbeAsync(AckSql(chain, owner));
        await AsProbeAsync(ChainSql(await RawScalarAsync("SELECT TOP (1) [ChangeRequestId] FROM [ReviewChains]", asProbe: false), owner, run: 2));
        await AsProbeAsync(ChainStartSql(owner));
        await AsProbeAsync($"UPDATE [ReviewChainStarts] SET [Count] = [Count] + 1 WHERE [UserId] = {owner} AND [Count] < 10");
        var counts = new List<int>();
        foreach (var table in InsertOnlyTables)
        {
            counts.Add(await RawScalarAsync($"SELECT COUNT(*) FROM [{table}]"));
        }

        Assert.AreEqual("2,1,1,1,1,1", string.Join(',', counts));
        Assert.AreEqual(2, await RawScalarAsync($"SELECT [Count] FROM [ReviewChainStarts] WHERE [UserId] = {owner}"));
    }

    private async Task SeedEveryTableAsync(int owner)
    {
        var chain = await SeedChainAsync(owner);
        await SqlAsync(StepStartSql(chain) + OutcomeSql(chain, step: 0) + FindingSql(chain) + AckSql(chain, owner) + ChainStartSql(owner));
        await SqlAsync($"INSERT INTO [ReviewFindingAnswers] ([FindingId], [UserId], [Kind], [AnsweredAtUtc]) SELECT [Id], {owner}, N'ProductionConfirmed', SYSUTCDATETIME() FROM [ReviewFindings] WHERE [ChainId] = {chain};");
    }

    private async Task<int> SeedChainAsync(int owner)
    {
        var request = await SeedChangeRequestAsync(owner);
        return await RawScalarAsync($"{ChainSql(request, owner, run: 1)} SELECT CAST(SCOPE_IDENTITY() AS int);", asProbe: false);
    }

    private Task<int> SeedChangeRequestAsync(int owner) =>
        RawScalarAsync(
            $"""
            DECLARE @project int, @environment int;
            INSERT INTO [Projects] ([CreationKey], [Key], [Name], [NameKey], [CreatedAtUtc], [CreatedByUserId], [Version])
            VALUES (NEWID(), N'billing', N'Billing', N'BILLING', SYSDATETIMEOFFSET(), {owner}, 0);
            SET @project = SCOPE_IDENTITY();
            INSERT INTO [Environments] ([CreationKey], [ProjectId], [Name], [Kind], [IsProduction], [SubscriptionId], [ResourceGroup], [ResourceGroupKey], [CreatedAtUtc], [CreatedByUserId], [Version])
            VALUES (NEWID(), @project, N'test', N'Dev', 0, NEWID(), N'rg-billing', N'RG-BILLING', SYSDATETIMEOFFSET(), {owner}, 0);
            SET @environment = SCOPE_IDENTITY();
            INSERT INTO [ChangeRequests] ([CreationKey], [ProjectId], [EnvironmentId], [RequesterUserId], [Origin], [StackName], [StackKey], [Status], [VersionCount], [CreatedAtUtc], [CreatedByUserId], [Version])
            VALUES (NEWID(), @project, @environment, {owner}, N'Form', N'billing', N'billing', N'Draft', 0, SYSDATETIMEOFFSET(), {owner}, 0);
            SELECT CAST(SCOPE_IDENTITY() AS int);
            """,
            asProbe: false);

    private static string ChainSql(int request, int owner, int run) =>
        "INSERT INTO [ReviewChains] ([CreationKey], [ChangeRequestId], [RequestVersion], [Side], [Run], [StartedByUserId], [CreatedAtUtc]) "
        + $"VALUES (NEWID(), {request}, 1, N'Requester', {run}, {owner}, SYSUTCDATETIME());";

    private static string StepStartSql(int chain) =>
        "INSERT INTO [ReviewStepStarts] ([ChainId], [Step], [ReviewerRole], [TurnId], [InputSha256], [StartedAtUtc]) "
        + $"VALUES ({chain}, 1, 'Requester1', 1, HASHBYTES('SHA2_256', N'input'), SYSUTCDATETIME());";

    private static string OutcomeSql(int chain, int step) =>
        "INSERT INTO [ReviewStepOutcomes] ([ChainId], [Step], [Outcome], [ReasonCode], [PromptVersion], [RefusedFindingCount], [CutCount], [CompletedAtUtc]) "
        + $"VALUES ({chain}, {step}, N'Ran', NULL, {(step == 0 ? "NULL" : $"'{Hash}'")}, 0, 0, SYSUTCDATETIME());";

    private static string FindingSql(int chain) =>
        "INSERT INTO [ReviewFindings] ([ChainId], [Step], [Code], [Tier], [Field], [SubjectSha256], [EvidenceRefsJson]) "
        + $"VALUES ({chain}, 0, 'production_environment', N'MustAnswer', N'environment', HASHBYTES('SHA2_256', N'subject'), N'[]');";

    private static string AnswerSql(int finding, int owner) =>
        $"INSERT INTO [ReviewFindingAnswers] ([FindingId], [UserId], [Kind], [AnsweredAtUtc]) VALUES ({finding}, {owner}, N'ProductionConfirmed', SYSUTCDATETIME());";

    private static string AckSql(int chain, int owner) =>
        $"INSERT INTO [ReviewInformationalAcks] ([ChainId], [UserId], [AcknowledgedAtUtc]) VALUES ({chain}, {owner}, SYSUTCDATETIME());";

    private static string ChainStartSql(int owner) =>
        $"INSERT INTO [ReviewChainStarts] ([UserId], [Day], [Count]) VALUES ({owner}, '2026-12-09', 1);";

    private async Task CreateProbeAsync() =>
        await SqlAsync($"CREATE USER [{Probe}] WITHOUT LOGIN; ALTER ROLE [{RuntimeRole}] ADD MEMBER [{Probe}];");

    // Its own connection, reverted in SQL even when the statement fails: a pooled connection must never stay impersonated.
    private async Task AsProbeAsync(string statement) => await RawScalarAsync($"{statement}; SELECT 0;", asProbe: true);

    private async Task<int> RawScalarAsync(string statement, bool asProbe = true)
    {
        var connectionString = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.Database.GetConnectionString()!));
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);
        await using var command = new SqlCommand(
            !asProbe ? statement : $"""
            EXECUTE AS USER = N'{Probe}';
            BEGIN TRY
                {statement}
                REVERT;
            END TRY
            BEGIN CATCH
                REVERT;
                THROW;
            END CATCH
            """,
            connection);
        return Convert.ToInt32(await command.ExecuteScalarAsync(TestContext.CancellationToken), CultureInfo.InvariantCulture);
    }

    private Task<int> RegisterAsync() =>
        InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

    private Task MigrateAsync() =>
        InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));

    private Task<T> ScalarAsync<T>(string sql) =>
        InScopeAsync<PlatformDbContext, T>(db => db.Database.SqlQueryRaw<T>(sql).SingleAsync(TestContext.CancellationToken));

    private Task SqlAsync(string sql) =>
        InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlRawAsync(sql, TestContext.CancellationToken));

    private async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        using var scope = _services!.CreateScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private async Task InScopeAsync<TService>(Func<TService, Task> operation)
        where TService : notnull
    {
        using var scope = _services!.CreateScope();
        await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
