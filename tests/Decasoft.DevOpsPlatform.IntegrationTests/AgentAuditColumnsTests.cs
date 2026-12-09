using System.Reflection;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: ledger rows can't be deleted between tests.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class AgentAuditColumnsTests
{
    // SQL Server's errors for a row a unique index refused, for a CHECK or FOREIGN KEY constraint that refused one, and THROW's.
    private const int DuplicateKey = 2601;
    private const int ConstraintViolation = 547;
    private const int Thrown = 50000;

    private const string PreviousMigration = "20261207204041_Notifications";
    private const string ThisMigration = "AgentAuditColumns";
    private const string ToolUseKeyIndex = "UX_AuditEntries_ConversationId_ToolUseId_Action_AgentTurnAttempt";
    private const string ToolUseKeyCheck = "CK_AuditEntries_ToolUseKey";
    private const string AgentChecks = "CK_AuditEntries_OutcomeCode,CK_AuditEntries_ToolName,CK_AuditEntries_ToolUseId,CK_AuditEntries_ToolUseKey";
    private const string Started = "agent.tool_call.started";
    private const string Completed = "agent.tool_call.completed";
    private const string AgentColumnsNull =
        "[ConversationId] IS NULL AND [AgentTurnId] IS NULL AND [AgentTurnAttempt] IS NULL AND [ToolUseId] IS NULL AND [ToolName] IS NULL "
        + "AND [ArgumentsSha256] IS NULL AND [ResultSha256] IS NULL AND [OutcomeCode] IS NULL";

    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly string Hash = new('c', 64);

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
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(At));
        services.AddScoped<ICurrentUser, NoUser>();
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
    public async Task TheSameToolCallRowWrittenTwiceLeavesOneRow()
    {
        await MigrateAsync();
        await InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01", Started, attempt: 1);

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01", Started, attempt: 1));

        Assert.AreEqual(DuplicateKey, error.Number);
        Assert.Contains(ToolUseKeyIndex, error.Message);
        Assert.AreEqual(1, await CountAsync("1 = 1"));
    }

    [TestMethod]
    public async Task TheToolCallsOtherActionsAttemptsAndConversationsAreRowsOfTheirOwn()
    {
        await MigrateAsync();

        await InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01", Started, attempt: 1);
        await InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01", Completed, attempt: 1);
        await InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01", Started, attempt: 2);
        await InsertAgentRowAsync(conversationId: 8, toolUseId: "toolu_01", Started, attempt: 1);

        Assert.AreEqual(4, await CountAsync("[ToolUseId] = N'toolu_01'"));
    }

    // Review rows are written before a step and again with its outcome under one action; they keep their CreationKey only.
    [TestMethod]
    public async Task RowsWithoutAToolUseIdAreNotHeldToTheToolCallKey()
    {
        await MigrateAsync();

        await InsertAgentRowAsync(conversationId: 7, toolUseId: null, "agent.submit_check", attempt: null);
        await InsertAgentRowAsync(conversationId: 7, toolUseId: null, "agent.submit_check", attempt: null);

        Assert.AreEqual(2, await CountAsync("[ConversationId] = 7"));
    }

    // The unique index treats NULLs as equal, so a key missing either part would not name one tool call.
    [TestMethod]
    [DataRow(null, 1, DisplayName = "No conversation")]
    [DataRow(7, null, DisplayName = "No turn attempt")]
    public async Task AToolCallRowWithoutItsConversationOrTurnAttemptIsRefused(int? conversationId, int? attempt)
    {
        await MigrateAsync();

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => InsertAgentRowAsync(conversationId, toolUseId: "toolu_01", Started, attempt));

        Assert.AreEqual(ConstraintViolation, error.Number);
        Assert.Contains(ToolUseKeyCheck, error.Message);
        Assert.AreEqual(0, await CountAsync("1 = 1"));
    }

    // The API's tool_use.id and tool names are ^[a-zA-Z0-9_-]+$; outcome codes are the platform's stable codes.
    [TestMethod]
    [DataRow("ToolUseId", "", DisplayName = "Empty tool-use id")]
    [DataRow("ToolUseId", "toolu_01.AbCd", DisplayName = "Tool-use id with a dot")]
    [DataRow("ToolUseId", "toolu_01 AbCd", DisplayName = "Tool-use id with a space")]
    [DataRow("ToolUseId", "toolu_01ÄbCd", DisplayName = "Tool-use id with a non-ASCII letter")]
    [DataRow("ToolName", "", DisplayName = "Empty tool name")]
    [DataRow("ToolName", "drafts.propose_storage.v1", DisplayName = "Tool name with a dot")]
    [DataRow("ToolName", "inventory search", DisplayName = "Tool name with a space")]
    [DataRow("OutcomeCode", "Not_found", DisplayName = "Outcome code with a capital")]
    [DataRow("OutcomeCode", "not found", DisplayName = "Outcome code with a space")]
    [DataRow("OutcomeCode", "not-found", DisplayName = "Outcome code with a hyphen")]
    public async Task AnAgentIdentifierOutsideItsCharacterSetIsRefused(string column, string value)
    {
        await MigrateAsync();

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(
            $"""
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [ConversationId], [AgentTurnAttempt], [{column}])
            VALUES (NEWID(), N'{Started}', SYSUTCDATETIME(), 7, 1, N'{value}');
            """));

        Assert.AreEqual(ConstraintViolation, error.Number);
        Assert.Contains($"CK_AuditEntries_{column}", error.Message);
        Assert.AreEqual(0, await CountAsync("1 = 1"));
    }

    // The API's ids are case-sensitive base62: two that differ only in case are two tool calls.
    [TestMethod]
    public async Task TwoToolUseIdsThatDifferOnlyInCaseAreTwoToolCalls()
    {
        await MigrateAsync();

        await InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01AbCdEf", Started, attempt: 1);
        await InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01abcdef", Started, attempt: 1);

        Assert.AreEqual(2, await CountAsync("[ConversationId] = 7"));
    }

    [TestMethod]
    public async Task TheAgentColumnsAreNullableWithTheDesignedTypes()
    {
        await MigrateAsync();

        await AssertAgentSchemaAsync();
    }

    [TestMethod]
    public async Task EveryAuditEntryFactoryStillWritesItsRowWithTheAgentColumnsNull()
    {
        await MigrateAsync();
        var requester = await RegisterAsync();
        var approver = await RegisterAsync();
        var entries = EveryKindOfEntry(requester, approver);

        await InScopeAsync<IServiceProvider>(async scope =>
        {
            var audit = scope.GetRequiredService<IAuditEntryRepository>();
            var unitOfWork = scope.GetRequiredService<IUnitOfWork>();
            // One save per entry, as the services write them: EF sends a batch of inserts as a MERGE, which the append-only ledger refuses.
            foreach (var entry in entries.Values)
            {
                audit.Add(entry);
                await unitOfWork.SaveAsync(TestContext.CancellationToken);
            }
        });

        var factories = typeof(AuditEntry).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.ReturnType == typeof(AuditEntry)).Select(m => m.Name);
        Assert.AreEqual(
            string.Join(',', factories.Order(StringComparer.Ordinal)),
            string.Join(',', entries.Keys.Order(StringComparer.Ordinal)),
            "A new way to make an audit entry is written here too, so this test still covers every writer.");
        // A platform run's end is the one non-agent entry that writes OutcomeCode (DOP-170); every other agent column stays null on it too.
        var runFinishedWithOnlyItsOutcome =
            $"[Action] = N'{AuditEntry.ChangeRequestRunFinished}' AND [OutcomeCode] = '{PlatformRunCodes.Succeeded}' AND "
            + AgentColumnsNull.Replace(" AND [OutcomeCode] IS NULL", string.Empty, StringComparison.Ordinal);
        Assert.AreEqual(
            $"{entries.Count}|{entries.Count - 1}|1",
            $"{await CountAsync("1 = 1")}|{await CountAsync(AgentColumnsNull)}|{await CountAsync(runFinishedWithOnlyItsOutcome)}");
    }

    [TestMethod]
    public async Task TheMigrationAddsTheAgentColumnsToALedgerWithRowsAndLeavesThoseRowsAsTheyWere()
    {
        await MigrateAsync(PreviousMigration);
        await InsertLedgerRowsAsync();
        var before = await ExistingColumnsAsync();

        await MigrateAsync();

        Assert.AreEqual(before, await ExistingColumnsAsync());
        Assert.AreEqual("2|2", $"{await CountAsync("1 = 1")}|{await CountAsync(AgentColumnsNull)}");
        Assert.AreEqual("APPEND_ONLY_LEDGER_TABLE", await ScalarAsync<string>("SELECT [ledger_type_desc] AS [Value] FROM sys.tables WHERE [name] = N'AuditEntries'"));
        await AssertAgentSchemaAsync();
    }

    // A generated script compiles each migration as one batch, which MigrateAsync never does (DOP-150).
    [TestMethod]
    public async Task TheMigrationAppliesAsASqlScriptToALedgerWithRows()
    {
        await MigrateAsync(PreviousMigration);
        await InsertLedgerRowsAsync();
        var before = await ExistingColumnsAsync();
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(PreviousMigration, ThisMigration)));

        await InScopeAsync<PlatformDbContext>(async db =>
        {
            await using var connection = new SqlConnection(db.Database.GetConnectionString());
            await connection.OpenAsync(TestContext.CancellationToken);
            foreach (var batch in Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline).Where(b => !string.IsNullOrWhiteSpace(b)))
            {
                await using var command = new SqlCommand(batch, connection);
                await command.ExecuteNonQueryAsync(TestContext.CancellationToken);
            }
        });

        Assert.AreEqual(before, await ExistingColumnsAsync());
        Assert.AreEqual("2|2", $"{await CountAsync("1 = 1")}|{await CountAsync(AgentColumnsNull)}");
        Assert.IsTrue(
            (await InScopeAsync<PlatformDbContext, IEnumerable<string>>(db => db.Database.GetAppliedMigrationsAsync(TestContext.CancellationToken))).Last().EndsWith($"_{ThisMigration}", StringComparison.Ordinal),
            "The script recorded the migration as applied.");
        await AssertAgentSchemaAsync();
    }

    // On a ledger DROP COLUMN only hides a column and Up adds empty ones, so a recorded tool call could be recorded again.
    [TestMethod]
    public async Task TheMigrationDoesNotComeDownWhileAToolCallIsRecorded()
    {
        await MigrateAsync();
        await InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01AbCdEf", Started, attempt: 1);
        var before = await AgentRowsAsync();

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => MigrateAsync(PreviousMigration));

        Assert.AreEqual(Thrown, error.Number);
        Assert.AreEqual(before, await AgentRowsAsync());
        var duplicate = await Assert.ThrowsExactlyAsync<SqlException>(() => InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01AbCdEf", Started, attempt: 1));
        Assert.AreEqual(DuplicateKey, duplicate.Number, "The tool call is still recorded once.");
        await AssertAgentSchemaAsync();
    }

    [TestMethod]
    [DataRow("[ConversationId]", "7")]
    [DataRow("[AgentTurnId]", "11")]
    [DataRow("[AgentTurnAttempt]", "1")]
    [DataRow("[ToolUseId], [ConversationId], [AgentTurnAttempt]", "'toolu_01AbCdEf', 7, 1")]
    [DataRow("[ToolName]", "'inventory_search'")]
    [DataRow("[ArgumentsSha256]", "HASHBYTES('SHA2_256', N'arguments')")]
    [DataRow("[ResultSha256]", "HASHBYTES('SHA2_256', N'result')")]
    [DataRow("[OutcomeCode]", "'ok'")]
    public async Task TheMigrationDoesNotComeDownWhileAnyAgentColumnHoldsAValue(string columns, string values)
    {
        await MigrateAsync();
        await SqlAsync($"INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], {columns}) VALUES (NEWID(), N'agent.submit_check', SYSUTCDATETIME(), {values});");
        var before = await AgentRowsAsync();

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => MigrateAsync(PreviousMigration));

        Assert.AreEqual(Thrown, error.Number);
        Assert.AreEqual(before, await AgentRowsAsync());
    }

    [TestMethod]
    public async Task TheMigrationComesDownAndGoesUpAgainWhileNoAgentColumnHoldsAValue()
    {
        await MigrateAsync();
        await InsertLedgerRowsAsync();

        await MigrateAsync(PreviousMigration);
        var down = await ScalarAsync<int>(
            """
            SELECT COUNT(*) AS [Value] FROM sys.columns WHERE [object_id] = OBJECT_ID(N'AuditEntries') AND [name] = N'ToolUseId'
            """);
        await MigrateAsync();
        await InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01AbCdEf", Started, attempt: 1);
        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01AbCdEf", Started, attempt: 1));

        Assert.AreEqual(0, down);
        Assert.AreEqual(DuplicateKey, error.Number);
        Assert.AreEqual(3, await CountAsync("1 = 1"), "The ledger kept its rows through the round trip.");
        await AssertAgentSchemaAsync();
    }

    private static Dictionary<string, AuditEntry> EveryKindOfEntry(int requester, int approver)
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
        SetId(typeof(AuditableEntity), project, 1);
        var verified = Approved(project, 42, requester, approver, out var approval);
        var failed = Approved(project, 43, requester, approver, out _);
        var rejected = Submitted(project, 44, requester);
        var cancelled = Request(project, 45, requester);
        var entries = new Dictionary<string, AuditEntry>
        {
            [nameof(AuditEntry.RequestCreated)] = AuditEntry.RequestCreated(Guid.NewGuid(), requester, cancelled, At),
            [nameof(AuditEntry.RequestVersionAdded)] = AuditEntry.RequestVersionAdded(Guid.NewGuid(), requester, rejected, At),
            [nameof(AuditEntry.RequestSubmitted)] = AuditEntry.RequestSubmitted(Guid.NewGuid(), requester, rejected, At),
            [nameof(AuditEntry.RequestApproved)] = AuditEntry.RequestApproved(Guid.NewGuid(), approval, At),
            [nameof(AuditEntry.RequestRejected)] =
                AuditEntry.RequestRejected(Guid.NewGuid(), rejected.Reject(rejected.Version, Guid.NewGuid(), approver, Hash, isProduction: false, At), "{\"reason\":\"No.\"}", At),
            [nameof(AuditEntry.ScriptDownloaded)] = AuditEntry.ScriptDownloaded(Guid.NewGuid(), requester, 42, 1, Hash, At),
        };

        cancelled.Cancel(cancelled.Version);
        entries[nameof(AuditEntry.RequestCancelled)] = AuditEntry.RequestCancelled(Guid.NewGuid(), requester, cancelled, At);
        verified.MarkRun(verified.Version, Guid.NewGuid(), requester, approvals: 1, isProduction: false, At);
        entries[nameof(AuditEntry.RequestMarkedRun)] = AuditEntry.RequestMarkedRun(Guid.NewGuid(), requester, verified, At);
        verified.MarkVerified(verified.Version);
        entries[nameof(AuditEntry.RequestVerified)] = AuditEntry.RequestVerified(Guid.NewGuid(), requester, verified, At);
        failed.MarkRun(failed.Version, Guid.NewGuid(), requester, approvals: 1, isProduction: false, At);
        failed.MarkFailed(failed.Version);
        entries[nameof(AuditEntry.RequestFailed)] = AuditEntry.RequestFailed(Guid.NewGuid(), requester, failed, At);
        entries[nameof(AuditEntry.RequestVerificationQueued)] = AuditEntry.RequestVerificationQueued(Guid.NewGuid(), requester, failed, At);
        entries[nameof(AuditEntry.RequestRetried)] = AuditEntry.RequestRetried(Guid.NewGuid(), requester, failed, At);
        var platformRun = Approved(project, 46, requester, approver, out _);
        entries[nameof(AuditEntry.RequestRunStarted)] = AuditEntry.RequestRunStarted(Guid.NewGuid(), requester, platformRun, At);
        entries[nameof(AuditEntry.RequestRunFinished)] =
            AuditEntry.RequestRunFinished(Guid.NewGuid(), requester, platformRun, PlatformRunCodes.Succeeded, At);

        var run = PreviewRun.Queue(Guid.NewGuid(), 42, 1, Hash, requester, "deployment", At);
        SetId(typeof(PreviewRun), run, 5);
        entries[nameof(AuditEntry.PreviewQueued)] = AuditEntry.PreviewQueued(Guid.NewGuid(), run, At);

        entries[nameof(AuditEntry.ProjectChange)] = AuditEntry.ProjectChange(Guid.NewGuid(), AuditEntry.ProjectCreated, requester, AuditSubject.Project, 1, "{\"key\":\"payments\"}", At);
        entries[nameof(AuditEntry.SettingChange)] = AuditEntry.SettingChange(
            Guid.NewGuid(), approver, 1, "{\"setting\":\"platform.execution\",\"before\":false,\"after\":true,\"reason\":\"Turned on for the first deploy.\"}", At);

        var refusal = InventoryRemovalRefusal.ForGroupScan(Guid.NewGuid(), Guid.NewGuid(), "rg-payments", 10, 9, new byte[InventoryRemovalRefusal.RemovalHashLength], null, At);
        SetId(typeof(InventoryRemovalRefusal), refusal, 3);
        refusal.Approve(refusal.Version, approver, Guid.NewGuid(), 0, At);
        entries[nameof(AuditEntry.RemovalApproved)] = AuditEntry.RemovalApproved(Guid.NewGuid(), refusal, At);
        entries[nameof(AuditEntry.RemovalApprovalUsed)] = AuditEntry.RemovalApprovalUsed(refusal, 8, At);
        return entries;
    }

    private static ChangeRequest Approved(Project project, int changeRequestId, int requester, int approver, out ChangeRequestDecision approval)
    {
        var request = Submitted(project, changeRequestId, requester);
        approval = request.Approve(request.Version, Guid.NewGuid(), approver, Hash, isProduction: false, At);
        return request;
    }

    private static ChangeRequest Submitted(Project project, int changeRequestId, int requester)
    {
        var request = Request(project, changeRequestId, requester);
        request.AddVersion(request.Version, Guid.NewGuid(), requester, Hash, [], At);
        request.Submit(request.Version);
        return request;
    }

    // The ids come from SQL Server on save; the subjects themselves are never saved, since the ledger has no foreign keys to them.
    private static ChangeRequest Request(Project project, int changeRequestId, int requester)
    {
        var request = ChangeRequest.Create(Guid.NewGuid(), project, 2, "storage", $"data{changeRequestId}", requester);
        SetId(typeof(AuditableEntity), request, changeRequestId);
        return request;
    }

    private static void SetId(Type declaringType, object entity, int id) => declaringType.GetProperty("Id")!.SetValue(entity, id);

    private Task<string> ExistingColumnsAsync() =>
        ScalarAsync<string>(
            """
            SELECT (SELECT [Id], [CreationKey], [Action], [ActorUserId], [OccurredAtUtc], [Subject], [SubjectId], [ChangeJson], [ChangeRequestId],
                [ChangeRequestVersion], [BundleHash], [PreviewRunId], [InventoryRunId], [RemovalHash]
                FROM [AuditEntries] ORDER BY [Id] FOR JSON PATH, INCLUDE_NULL_VALUES) AS [Value]
            """);

    private Task<string> AgentRowsAsync() =>
        ScalarAsync<string>(
            """
            SELECT (SELECT [Id], [CreationKey], [Action], [ConversationId], [AgentTurnId], [AgentTurnAttempt], [ToolUseId], [ToolName], [ArgumentsSha256],
                [ResultSha256], [OutcomeCode]
                FROM [AuditEntries] ORDER BY [Id] FOR JSON PATH, INCLUDE_NULL_VALUES) AS [Value]
            """);

    private Task InsertLedgerRowsAsync() =>
        SqlAsync(
            $"""
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [Subject], [SubjectId], [ChangeJson])
            VALUES (NEWID(), N'{AuditEntry.ProjectCreated}', '2026-12-07T09:00:00+00:00', N'Project', 1, N'[]');
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [ChangeRequestId], [ChangeRequestVersion], [BundleHash])
            VALUES (NEWID(), N'{AuditEntry.ChangeRequestSubmitted}', '2026-12-07T09:05:00+00:00', 42, 1, '{Hash}');
            """);

    private async Task AssertAgentSchemaAsync()
    {
        var columns = await ScalarAsync<string>(
            """
            SELECT COALESCE(STRING_AGG(CONCAT([name], ' ', TYPE_NAME([user_type_id]), '(', [max_length], ') ',
                IIF([collation_name] <> CONVERT(sysname, DATABASEPROPERTYEX(DB_NAME(), 'Collation')), [collation_name] + ' ', ''),
                IIF([is_nullable] = 1, 'NULL', 'NOT NULL')), ';'), '') AS [Value]
            FROM sys.columns
            WHERE [object_id] = OBJECT_ID(N'AuditEntries')
                AND [name] IN (N'ConversationId', N'AgentTurnId', N'AgentTurnAttempt', N'ToolUseId', N'ToolName', N'ArgumentsSha256', N'ResultSha256', N'OutcomeCode')
            """);
        Assert.AreEqual(
            "AgentTurnAttempt tinyint(1) NULL;AgentTurnId int(4) NULL;ArgumentsSha256 binary(32) NULL;ConversationId int(4) NULL;"
            + "OutcomeCode varchar(64) NULL;ResultSha256 binary(32) NULL;ToolName varchar(96) NULL;ToolUseId varchar(64) Latin1_General_100_BIN2 NULL",
            string.Join(';', columns.Split(';').Order(StringComparer.Ordinal)));

        Assert.AreEqual(
            "1|([ToolUseId] IS NOT NULL)|ConversationId,ToolUseId,Action,AgentTurnAttempt",
            await ScalarAsync<string>(
                $"""
                SELECT CONCAT(i.[is_unique], '|', i.[filter_definition], '|',
                    (SELECT STRING_AGG(c.[name], ',') WITHIN GROUP (ORDER BY ic.[key_ordinal])
                     FROM sys.index_columns ic JOIN sys.columns c ON c.[object_id] = ic.[object_id] AND c.[column_id] = ic.[column_id]
                     WHERE ic.[object_id] = i.[object_id] AND ic.[index_id] = i.[index_id])) AS [Value]
                FROM sys.indexes i
                WHERE i.[object_id] = OBJECT_ID(N'AuditEntries') AND i.[name] = N'{ToolUseKeyIndex}'
                """));

        Assert.AreEqual(
            AgentChecks,
            await ScalarAsync<string>(
                """
                SELECT COALESCE(STRING_AGG([name], ',') WITHIN GROUP (ORDER BY [name]), '') AS [Value]
                FROM sys.check_constraints
                WHERE [parent_object_id] = OBJECT_ID(N'AuditEntries') AND [name] NOT IN (N'CK_AuditEntries_BundleHash', N'CK_AuditEntries_ReviewerPromptVersion')
                    AND [is_not_trusted] = 0 AND [is_disabled] = 0
                """),
            "The checks were validated against the rows already in the table.");
    }

    private Task InsertAgentRowAsync(int? conversationId, string? toolUseId, string action, int? attempt) =>
        SqlAsync(
            $"""
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [ConversationId], [AgentTurnId], [AgentTurnAttempt], [ToolUseId], [ToolName],
                [ArgumentsSha256], [OutcomeCode])
            VALUES (NEWID(), N'{action}', SYSUTCDATETIME(), {Literal(conversationId)}, 11, {Literal(attempt)}, {(toolUseId is null ? "NULL" : $"'{toolUseId}'")},
                'inventory_search', HASHBYTES('SHA2_256', N'arguments'), 'ok');
            """);

    private static string Literal(int? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "NULL";

    private Task<int> RegisterAsync() =>
        InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

    private Task MigrateAsync(string? target = null) =>
        InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(target, TestContext.CancellationToken));

    private Task<int> CountAsync(string where) =>
        ScalarAsync<int>($"SELECT COUNT(*) AS [Value] FROM [AuditEntries] WHERE {where}");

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

    // Registration runs with no user, as sign-in does.
    private sealed class NoUser : ICurrentUser
    {
        public int UserId => throw Refused();

        public Guid ObjectId => throw Refused();

        public IReadOnlyList<string> Roles => throw Refused();

        private static InvalidOperationException Refused() => new("These writes must not need a signed-in user.");
    }
}
