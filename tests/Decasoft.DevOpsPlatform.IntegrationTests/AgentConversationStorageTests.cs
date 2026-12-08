using System.Globalization;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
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
public sealed partial class AgentConversationStorageTests
{
    private const int DuplicateKey = 2601;
    private const int DuplicateConstraintKey = 2627;
    private const int PermissionDenied = 229;
    private const int Thrown = 50000;

    private const string PreviousMigration = "20261208015757_AgentAuditColumns";
    private const string ThisMigration = "AgentConversations";
    private const string RuntimeRole = "devopsapp_runtime";
    private const string Probe = "runtime_probe";
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    // The procedure refuses a time ahead of the database clock, so the fake clock starts at the real one.
    private static readonly DateTimeOffset Now = TimeProvider.System.GetUtcNow();
    private static readonly string[] InsertOnlyTables = ["ConversationMessages", "AgentToolCallStarts", "AgentToolCallResults", "AgentModelCalls"];

    // A column each table can set to itself: an IDENTITY column can't be updated at all, whoever asks.
    private static readonly Dictionary<string, string> UpdatableColumns = new(StringComparer.Ordinal)
    {
        ["ConversationMessages"] = "InContext",
        ["AgentToolCallStarts"] = "StartedAtUtc",
        ["AgentToolCallResults"] = "IsError",
        ["AgentModelCalls"] = "Attempt",
    };

    private readonly LostCommitAnswer _commits = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly TestCurrentUser _user = new();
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
        services.AddPersistence($"{TestSqlServer.ConnectionString};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.ConfigureDbContext<PlatformDbContext>(options => options.AddInterceptors(_commits));
        services.AddSingleton<TimeProvider>(_time);
        services.AddScoped<ICurrentUser>(_ => _user);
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
    public async Task TheMigrationCreatesTheTablesWithoutAForeignKeyFromTheLedger()
    {
        await MigrateAsync();

        Assert.AreEqual(
            "AgentModelCalls,AgentToolCallResults,AgentToolCallStarts,AgentTurns,ConversationMessages,Conversations,PromptVersions",
            await ScalarAsync<string>(
                """
                SELECT STRING_AGG([name], ',') WITHIN GROUP (ORDER BY [name]) AS [Value] FROM sys.tables
                WHERE [name] IN (N'Conversations', N'ConversationMessages', N'AgentTurns', N'AgentModelCalls', N'AgentToolCallStarts', N'AgentToolCallResults', N'PromptVersions')
                """));
        Assert.AreEqual(
            0,
            await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM sys.foreign_keys WHERE [parent_object_id] = OBJECT_ID(N'AuditEntries') AND [referenced_object_id] <> OBJECT_ID(N'Users')"),
            "Retention deletes conversations and turns while their ledger rows stay (docs/23 §7).");
        Assert.AreEqual("char(64) NULL", await ScalarAsync<string>(
            """
            SELECT CONCAT(TYPE_NAME([user_type_id]), '(', [max_length], ') ', IIF([is_nullable] = 1, 'NULL', 'NOT NULL')) AS [Value]
            FROM sys.columns WHERE [object_id] = OBJECT_ID(N'AuditEntries') AND [name] = N'ReviewerPromptVersion'
            """));
    }

    // A generated script compiles each migration as one batch, which MigrateAsync never does (DOP-150).
    [TestMethod]
    public async Task TheMigrationAppliesAsASqlScriptToADatabaseWithRows()
    {
        await MigrateAsync(PreviousMigration);
        var owner = await RegisterAsync();
        await SqlAsync(
            $"""
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [ConversationId], [AgentTurnId], [AgentTurnAttempt], [ToolUseId], [ToolName])
            VALUES (NEWID(), N'agent.tool_call.started', '2027-12-01T09:00:00+00:00', 7, 11, 1, 'toolu_01', 'projects_list_mine_v1');
            """);
        var before = await LedgerAsync();
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(PreviousMigration, ThisMigration)));

        await InScopeAsync<PlatformDbContext>(async db =>
        {
            await using var connection = new SqlConnection(db.Database.GetConnectionString());
            await connection.OpenAsync(TestContext.CancellationToken);
            // As sqlcmd runs a script without -I; SqlClient alone would hide a procedure created with it off.
            await using (var sqlcmdDefault = new SqlCommand("SET QUOTED_IDENTIFIER OFF;", connection))
            {
                await sqlcmdDefault.ExecuteNonQueryAsync(TestContext.CancellationToken);
            }

            foreach (var batch in Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline).Where(b => !string.IsNullOrWhiteSpace(b)))
            {
                await using var command = new SqlCommand(batch, connection);
                await command.ExecuteNonQueryAsync(TestContext.CancellationToken);
            }
        });

        Assert.AreEqual(before, await LedgerAsync());
        Assert.IsTrue(
            (await InScopeAsync<PlatformDbContext, IEnumerable<string>>(db => db.Database.GetAppliedMigrationsAsync(TestContext.CancellationToken))).Last().EndsWith($"_{ThisMigration}", StringComparison.Ordinal),
            "The script recorded the migration as applied.");
        Assert.AreEqual(1, await ScalarAsync<int>($"SELECT COUNT(*) AS [Value] FROM sys.database_principals WHERE [name] = N'{RuntimeRole}' AND [type] = 'R'"));
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM sys.procedures WHERE [name] = N'DeleteExpiredConversation'"));
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT OBJECTPROPERTY(OBJECT_ID(N'dbo.DeleteExpiredConversation'), 'ExecIsQuotedIdentOn') AS [Value]"), "Its DELETE on AgentTurns needs it: the table has a filtered index.");
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM sys.check_constraints WHERE [name] = N'CK_AuditEntries_ReviewerPromptVersion' AND [is_not_trusted] = 0 AND [is_disabled] = 0"), "Validated against the ledger's rows.");
        await MigrateAsync();
        var conversation = await SeedConversationAsync(owner, Now.AddDays(-400));
        Assert.AreEqual(1, await DeleteExpiredAsync(conversation.ConversationId, 365), "The procedure the script made works.");
    }

    [TestMethod]
    public async Task TheMigrationDoesNotComeDownWhileALedgerRowHoldsAReviewerPromptVersion()
    {
        await MigrateAsync();
        await SqlAsync($"INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [ReviewerPromptVersion]) VALUES (NEWID(), N'agent.submit_check', SYSUTCDATETIME(), '{Hash}');");

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => MigrateAsync(PreviousMigration));

        Assert.AreEqual(Thrown, error.Number);
        Assert.AreEqual(1, await ScalarAsync<int>($"SELECT COUNT(*) AS [Value] FROM [AuditEntries] WHERE [ReviewerPromptVersion] = '{Hash}'"));
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM sys.tables WHERE [name] = N'Conversations'"), "Nothing of the migration came down.");
    }

    // A later Up restarts IDENTITY at 1, so an old ledger row would name somebody else's new conversation.
    [TestMethod]
    [DataRow(true, false, DisplayName = "A conversation")]
    [DataRow(false, true, DisplayName = "Only a ledger row naming a conversation")]
    public async Task TheMigrationDoesNotComeDownWhileAConversationOrALedgerRowNamingOneExists(bool conversation, bool ledgerRow)
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        if (conversation)
        {
            await SqlAsync(ConversationSql(owner, "NEWID()"));
        }

        if (ledgerRow)
        {
            await SqlAsync("INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [ConversationId], [AgentTurnId]) VALUES (NEWID(), N'agent.turn.finished', SYSUTCDATETIME(), 7, 11);");
        }

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => MigrateAsync(PreviousMigration));

        Assert.AreEqual(Thrown, error.Number);
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM sys.tables WHERE [name] = N'Conversations'"), "Nothing of the migration came down.");
    }

    [TestMethod]
    public async Task TheMigrationComesDownAndGoesUpAgainWhileNothingNamesAConversationOrAReviewerPromptVersion()
    {
        await MigrateAsync();
        await RegisterAsync();

        await MigrateAsync(PreviousMigration);
        var down = await ScalarAsync<int>(
            $"SELECT COUNT(*) AS [Value] FROM sys.objects WHERE [name] IN (N'Conversations', N'DeleteExpiredConversation') OR [name] = N'{RuntimeRole}'");
        var role = await ScalarAsync<int>($"SELECT COUNT(*) AS [Value] FROM sys.database_principals WHERE [name] = N'{RuntimeRole}'");
        await MigrateAsync();

        Assert.AreEqual("0|0", $"{down}|{role}");
        Assert.AreEqual(1, await ScalarAsync<int>($"SELECT COUNT(*) AS [Value] FROM sys.database_principals WHERE [name] = N'{RuntimeRole}'"));
    }

    [TestMethod]
    [DataRow("UX_Conversations_CreationKey", DisplayName = "CreationKey on Conversations")]
    [DataRow("UX_ConversationMessages_CreationKey", DisplayName = "CreationKey on ConversationMessages")]
    [DataRow("UX_AgentTurns_CreationKey", DisplayName = "CreationKey on AgentTurns")]
    [DataRow("UX_ConversationMessages_ConversationId_Sequence", DisplayName = "(ConversationId, Sequence)")]
    [DataRow("AK_AgentToolCallStarts_ConversationId_ToolUseId", DisplayName = "(ConversationId, ToolUseId) on starts")]
    [DataRow("UX_AgentToolCallResults_ConversationId_ToolUseId", DisplayName = "(ConversationId, ToolUseId) on results")]
    [DataRow("UX_AgentModelCalls_TurnId_Sequence_Attempt", DisplayName = "(TurnId, Sequence, Attempt) on model calls")]
    [DataRow("UX_PromptVersions_PromptVersion", DisplayName = "The PromptVersions key")]
    public async Task EachUniqueKeyRefusesASecondRow(string index)
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var seeded = await SeedConversationAsync(owner, Now);
        var key = $"'{Guid.NewGuid()}'";
        var (first, second) = index switch
        {
            "UX_Conversations_CreationKey" => (ConversationSql(owner, key), ConversationSql(owner, key)),
            "UX_ConversationMessages_CreationKey" => (MessageSql(seeded.ConversationId, key, sequence: 2), MessageSql(seeded.ConversationId, key, sequence: 3)),
            "UX_AgentTurns_CreationKey" => (TurnSql(seeded.ConversationId, "Completed", key), TurnSql(seeded.ConversationId, "Completed", key)),
            "UX_ConversationMessages_ConversationId_Sequence" => (null, MessageSql(seeded.ConversationId, "NEWID()", sequence: 1)),
            "AK_AgentToolCallStarts_ConversationId_ToolUseId" => (null, StartSql(seeded.ConversationId, seeded.TurnId, SeededToolUseId)),
            "UX_AgentToolCallResults_ConversationId_ToolUseId" => (null, ResultSql(seeded.ConversationId, SeededToolUseId)),
            "UX_AgentModelCalls_TurnId_Sequence_Attempt" => (null, ModelCallSql(seeded.TurnId, sequence: 1, attempt: 1)),
            _ => (null, PromptVersionSql()),
        };
        if (first is not null)
        {
            await SqlAsync(first);
        }

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(second));

        Assert.AreEqual(index.StartsWith("AK_", StringComparison.Ordinal) ? DuplicateConstraintKey : DuplicateKey, error.Number);
        Assert.Contains(index, error.Message);
    }

    // The API's ids are case-sensitive base62, and the ledger keys them by code point: two that differ only in case are two calls.
    [TestMethod]
    public async Task TwoToolUseIdsThatDifferOnlyInCaseAreTwoToolCallStarts()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var seeded = await SeedConversationAsync(owner, Now);

        await SqlAsync(StartSql(seeded.ConversationId, seeded.TurnId, "toolu_02AbCdEf"));
        await SqlAsync(StartSql(seeded.ConversationId, seeded.TurnId, "toolu_02abcdef"));

        Assert.AreEqual(2, await ScalarAsync<int>($"SELECT COUNT(*) AS [Value] FROM [AgentToolCallStarts] WHERE [ConversationId] = {seeded.ConversationId} AND [ToolUseId] LIKE 'toolu_02%'"));
    }

    [TestMethod]
    [DataRow("Queued", "Queued")]
    [DataRow("Queued", "Running")]
    [DataRow("Running", "Queued")]
    public async Task ASecondQueuedOrRunningTurnInOneConversationIsRefused(string first, string second)
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var seeded = await SeedConversationAsync(owner, Now);
        await SqlAsync(TurnSql(seeded.ConversationId, first));

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(TurnSql(seeded.ConversationId, second)));
        await SqlAsync(TurnSql(seeded.ConversationId, "Completed"));

        Assert.AreEqual(DuplicateKey, error.Number);
        Assert.Contains("UX_AgentTurns_ActivePerConversation", error.Message);
    }

    [TestMethod]
    public async Task AsTheRuntimeRoleUpdateAndDeleteAreRefusedOnEachInsertOnlyTable()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        await SeedConversationAsync(owner, Now);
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

        CollectionAssert.AreEqual(
            InsertOnlyTables.SelectMany(t => new[] { $"{t}:UPDATE:{PermissionDenied}", $"{t}:DELETE:{PermissionDenied}" }).ToArray(),
            refused.ToArray());
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [ConversationMessages]"), "Nothing was changed.");
    }

    [TestMethod]
    public async Task AsTheRuntimeRoleInsertAndSelectSucceedOnEachInsertOnlyTable()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var seeded = await SeedConversationAsync(owner, Now);
        await CreateProbeAsync();

        await AsProbeAsync(MessageSql(seeded.ConversationId, "NEWID()", sequence: 2));
        await AsProbeAsync(StartSql(seeded.ConversationId, seeded.TurnId, "toolu_03"));
        await AsProbeAsync(ResultSql(seeded.ConversationId, "toolu_03"));
        await AsProbeAsync(ModelCallSql(seeded.TurnId, sequence: 2, attempt: 1));
        var counts = new List<int>();
        foreach (var table in InsertOnlyTables)
        {
            counts.Add(await RawScalarAsync($"SELECT COUNT(*) FROM [{table}]"));
        }

        Assert.AreEqual("2,2,2,2", string.Join(',', counts));
    }

    [TestMethod]
    public async Task AsTheRuntimeRoleTheRetentionProcedureDeletesAnEligibleConversation()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var seeded = await SeedConversationAsync(owner, Now.AddDays(-400));
        await CreateProbeAsync();

        var deleted = await RawScalarAsync(
            $"""
            DECLARE @Deleted int;
            EXEC dbo.DeleteExpiredConversation @ConversationId = {seeded.ConversationId}, @RetentionDays = 365, @NowUtc = '{Now:O}', @Deleted = @Deleted OUTPUT;
            SELECT @Deleted;
            """);

        Assert.AreEqual(1, deleted);
        Assert.AreEqual("0|0", $"{await CountAsync("Conversations", seeded.ConversationId)}|{await CountAsync("ConversationMessages", seeded.ConversationId)}");
    }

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

    private static string MessageSql(int conversationId, string creationKey, int sequence) =>
        $"INSERT INTO [ConversationMessages] ([CreationKey], [ConversationId], [Sequence], [Role], [Origin], [ContentJson], [ContentSha256], [InContext], [CreatedAtUtc]) "
        + $"VALUES ({creationKey}, {conversationId}, {sequence}, N'User', N'UserTyped', N'[]', HASHBYTES('SHA2_256', N'[]'), 1, SYSUTCDATETIME());";

    private static string ConversationSql(int owner, string creationKey) =>
        "INSERT INTO [Conversations] ([PublicId], [CreationKey], [OwnerUserId], [Status], [CountedRefusals], [CreatedAtUtc], [LastActivityUtc], [Version]) "
        + $"VALUES (NEWID(), {creationKey}, {owner}, N'Open', 0, SYSUTCDATETIME(), SYSUTCDATETIME(), 0);";

    private static string TurnSql(int conversationId, string status, string creationKey = "NEWID()") =>
        "INSERT INTO [AgentTurns] ([CreationKey], [ConversationId], [Kind], [Status], [Attempt], [DeadlineUtc], [CancelRequested], [ModelCalls], [ToolCalls], [CreatedAtUtc], [Version]) "
        + $"VALUES ({creationKey}, {conversationId}, N'Chat', N'{status}', 0, SYSUTCDATETIME(), 0, 0, 0, SYSUTCDATETIME(), 0);";

    private static string PromptVersionSql() => $"INSERT INTO [PromptVersions] ([PromptVersion], [Role], [PromptBytes]) VALUES ('{Hash}', 'Chat', 100);";

    private static string StartSql(int conversationId, int turnId, string toolUseId) =>
        "INSERT INTO [AgentToolCallStarts] ([ConversationId], [ToolUseId], [TurnId], [ToolName], [InputJson], [InputSha256], [StartedAtUtc]) "
        + $"VALUES ({conversationId}, '{toolUseId}', {turnId}, 'projects_list_mine_v1', N'[]', HASHBYTES('SHA2_256', N'[]'), SYSUTCDATETIME());";

    private static string ResultSql(int conversationId, string toolUseId) =>
        "INSERT INTO [AgentToolCallResults] ([ConversationId], [ToolUseId], [ResultJson], [ResultSha256], [IsError], [CompletedAtUtc]) "
        + $"VALUES ({conversationId}, '{toolUseId}', N'[]', HASHBYTES('SHA2_256', N'[]'), 0, SYSUTCDATETIME());";

    private static string ModelCallSql(int turnId, int sequence, int attempt) =>
        "INSERT INTO [AgentModelCalls] ([TurnId], [Sequence], [Attempt], [CacheReadTokens], [CacheWriteTokens], [SettledMicroUsd], [CompletedAtUtc]) "
        + $"VALUES ({turnId}, {sequence}, {attempt}, 0, 0, 0, SYSUTCDATETIME());";

    private Task<string> LedgerAsync() =>
        ScalarAsync<string>(
            """
            SELECT (SELECT [Id], [CreationKey], [Action], [ActorUserId], [OccurredAtUtc], [ChangeRequestId], [ChangeRequestVersion], [BundleHash], [ConversationId],
                [AgentTurnId], [AgentTurnAttempt], [ToolUseId], [ToolName]
                FROM [AuditEntries] ORDER BY [Id] FOR JSON PATH, INCLUDE_NULL_VALUES) AS [Value]
            """);

    private Task<int> CountAsync(string table, int conversationId) =>
        ScalarAsync<int>(table == "Conversations"
            ? $"SELECT COUNT(*) AS [Value] FROM [Conversations] WHERE [Id] = {conversationId}"
            : table == "AgentModelCalls"
                ? $"SELECT COUNT(*) AS [Value] FROM [AgentModelCalls] m JOIN [AgentTurns] t ON t.[Id] = m.[TurnId] WHERE t.[ConversationId] = {conversationId}"
                : $"SELECT COUNT(*) AS [Value] FROM [{table}] WHERE [ConversationId] = {conversationId}");

    private Task<int> RegisterAsync() =>
        InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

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
