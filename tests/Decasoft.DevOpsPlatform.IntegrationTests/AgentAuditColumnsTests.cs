using System.Reflection;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A database per test: ledger rows can't be deleted between tests.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class AgentAuditColumnsTests
{
    // SQL Server's errors for a row a unique index refused, and for a CHECK or FOREIGN KEY constraint that refused one.
    private const int DuplicateKey = 2601;
    private const int ConstraintViolation = 547;

    private const string PreviousMigration = "20261207204041_Notifications";
    private const string ToolUseKeyIndex = "UX_AuditEntries_ConversationId_ToolUseId_Action_AgentTurnAttempt";
    private const string ToolUseKeyCheck = "CK_AuditEntries_ToolUseKey";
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

    [TestMethod]
    public async Task TheAgentColumnsAreNullableWithTheDesignedTypes()
    {
        await MigrateAsync();

        var columns = await ScalarAsync<string>(
            """
            SELECT COALESCE(STRING_AGG(CONCAT([name], ' ', TYPE_NAME([user_type_id]), '(', [max_length], ') ', IIF([is_nullable] = 1, 'NULL', 'NOT NULL')), ';'), '') AS [Value]
            FROM sys.columns
            WHERE [object_id] = OBJECT_ID(N'AuditEntries')
                AND [name] IN (N'ConversationId', N'AgentTurnId', N'AgentTurnAttempt', N'ToolUseId', N'ToolName', N'ArgumentsSha256', N'ResultSha256', N'OutcomeCode')
            """);

        Assert.AreEqual(
            "AgentTurnAttempt tinyint(1) NULL;AgentTurnId int(4) NULL;ArgumentsSha256 binary(32) NULL;ConversationId int(4) NULL;"
            + "OutcomeCode nvarchar(128) NULL;ResultSha256 binary(32) NULL;ToolName nvarchar(192) NULL;ToolUseId nvarchar(128) NULL",
            string.Join(';', columns.Split(';').Order(StringComparer.Ordinal)));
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
        Assert.AreEqual($"{entries.Count}|{entries.Count}", $"{await CountAsync("1 = 1")}|{await CountAsync(AgentColumnsNull)}");
    }

    [TestMethod]
    public async Task TheMigrationAddsTheAgentColumnsToALedgerWithRowsAndLeavesThoseRowsAsTheyWere()
    {
        await MigrateAsync(PreviousMigration);
        await SqlAsync(
            $"""
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [Subject], [SubjectId], [ChangeJson])
            VALUES (NEWID(), N'{AuditEntry.ProjectCreated}', '2026-12-07T09:00:00+00:00', N'Project', 1, N'[]');
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [ChangeRequestId], [ChangeRequestVersion], [BundleHash])
            VALUES (NEWID(), N'{AuditEntry.ChangeRequestSubmitted}', '2026-12-07T09:05:00+00:00', 42, 1, '{Hash}');
            """);
        var before = await ExistingColumnsAsync();

        await MigrateAsync();

        Assert.AreEqual(before, await ExistingColumnsAsync());
        Assert.AreEqual("2|2", $"{await CountAsync("1 = 1")}|{await CountAsync(AgentColumnsNull)}");
        Assert.AreEqual("APPEND_ONLY_LEDGER_TABLE", await ScalarAsync<string>("SELECT [ledger_type_desc] AS [Value] FROM sys.tables WHERE [name] = N'AuditEntries'"));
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
            1,
            await ScalarAsync<int>($"SELECT COUNT(*) AS [Value] FROM sys.check_constraints WHERE [name] = N'{ToolUseKeyCheck}' AND [is_not_trusted] = 0 AND [is_disabled] = 0"),
            "The check was validated against the rows already in the table.");
    }

    [TestMethod]
    public async Task TheMigrationComesDownWithAToolCallRecordedAndGoesUpAgain()
    {
        await MigrateAsync();
        await InsertAgentRowAsync(conversationId: 7, toolUseId: "toolu_01", Started, attempt: 1);

        await MigrateAsync(PreviousMigration);
        var down = await ScalarAsync<int>(
            """
            SELECT COUNT(*) AS [Value] FROM sys.columns WHERE [object_id] = OBJECT_ID(N'AuditEntries') AND [name] = N'ToolUseId'
            """);
        await MigrateAsync();
        await InsertAgentRowAsync(conversationId: 9, toolUseId: "toolu_02", Started, attempt: 1);
        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => InsertAgentRowAsync(conversationId: 9, toolUseId: "toolu_02", Started, attempt: 1));

        Assert.AreEqual(0, down);
        Assert.AreEqual(DuplicateKey, error.Number);
        Assert.AreEqual(2, await CountAsync("1 = 1"), "The ledger kept the first row through the round trip.");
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
        verified.MarkRun(verified.Version);
        entries[nameof(AuditEntry.RequestMarkedRun)] = AuditEntry.RequestMarkedRun(Guid.NewGuid(), requester, verified, At);
        verified.MarkVerified(verified.Version);
        entries[nameof(AuditEntry.RequestVerified)] = AuditEntry.RequestVerified(Guid.NewGuid(), requester, verified, At);
        failed.MarkRun(failed.Version);
        failed.MarkFailed(failed.Version);
        entries[nameof(AuditEntry.RequestFailed)] = AuditEntry.RequestFailed(Guid.NewGuid(), requester, failed, At);

        var run = PreviewRun.Queue(Guid.NewGuid(), 42, 1, Hash, requester, "deployment", At);
        SetId(typeof(PreviewRun), run, 5);
        entries[nameof(AuditEntry.PreviewQueued)] = AuditEntry.PreviewQueued(Guid.NewGuid(), run, At);

        entries[nameof(AuditEntry.ProjectChange)] = AuditEntry.ProjectChange(Guid.NewGuid(), AuditEntry.ProjectCreated, requester, AuditSubject.Project, 1, "{\"key\":\"payments\"}", At);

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

    private Task InsertAgentRowAsync(int? conversationId, string? toolUseId, string action, int? attempt) =>
        SqlAsync(
            $"""
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [ConversationId], [AgentTurnId], [AgentTurnAttempt], [ToolUseId], [ToolName],
                [ArgumentsSha256], [OutcomeCode])
            VALUES (NEWID(), N'{action}', SYSUTCDATETIME(), {Literal(conversationId)}, 11, {Literal(attempt)}, {(toolUseId is null ? "NULL" : $"N'{toolUseId}'")},
                N'inventory.search', HASHBYTES('SHA2_256', N'arguments'), N'ok');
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
