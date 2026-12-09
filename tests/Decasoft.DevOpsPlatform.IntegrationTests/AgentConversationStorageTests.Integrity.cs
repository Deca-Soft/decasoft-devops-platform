using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.ArchitectureTests;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

public sealed partial class AgentConversationStorageTests
{
    private const int ConstraintRefused = 547;

    [TestMethod]
    public async Task AToolCallStartNamingAnotherConversationsTurnIsRefused()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var mine = await SeedConversationAsync(owner, Now);
        var other = await SeedConversationAsync(owner, Now);

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(StartSql(mine.ConversationId, other.TurnId, "toolu_09")));

        Assert.AreEqual(ConstraintRefused, error.Number);
        Assert.Contains("FK_AgentToolCallStarts_AgentTurns_TurnId_ConversationId", error.Message);
    }

    [TestMethod]
    public async Task AToolCallResultWithoutItsStartInTheSameConversationIsRefused()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var mine = await SeedConversationAsync(owner, Now);
        var other = await SeedConversationAsync(owner, Now);
        await SqlAsync(StartSql(mine.ConversationId, mine.TurnId, "toolu_11"));

        var noStart = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(ResultSql(mine.ConversationId, "toolu_10")));
        var othersStart = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(ResultSql(other.ConversationId, "toolu_11")));

        Assert.AreEqual($"{ConstraintRefused}|{ConstraintRefused}", $"{noStart.Number}|{othersStart.Number}");
        Assert.Contains("FK_AgentToolCallResults_AgentToolCallStarts_ConversationId_ToolUseId", noStart.Message);
    }

    [TestMethod]
    [DataRow("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF", DisplayName = "Upper-case hex")]
    [DataRow("0123456789abcdef", DisplayName = "Shorter than a hash")]
    [DataRow("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdeg", DisplayName = "Not hex")]
    public async Task AReviewerPromptVersionThatIsNotALowerHexHashIsRefused(string value)
    {
        await MigrateAsync();

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(
            $"INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [ReviewerPromptVersion]) VALUES (NEWID(), N'agent.submit_check', SYSUTCDATETIME(), '{value}');"));

        Assert.AreEqual(ConstraintRefused, error.Number);
        Assert.Contains("CK_AuditEntries_ReviewerPromptVersion", error.Message);
    }

    // Under read committed snapshot, as on Azure SQL, a plain read of the ledger would not see the submission in flight.
    [TestMethod]
    public async Task RetentionWaitsForASubmissionCommittingMeanwhileAndKeepsTheConversation()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var request = await SeedChangeRequestAsync(owner, "data3");
        var linked = await SeedConversationAsync(owner, Now.AddDays(-Retention - 30), draftRequestId: request);
        await SqlAsync("ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;");
        SqlConnection.ClearAllPools();
        var connectionString = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.Database.GetConnectionString()!));
        await using var other = new SqlConnection(connectionString);
        await other.OpenAsync(TestContext.CancellationToken);
        await using var submission = (SqlTransaction)await other.BeginTransactionAsync(TestContext.CancellationToken);
        await using (var insert = new SqlCommand(
            $"""
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [ActorUserId], [OccurredAtUtc], [ChangeRequestId], [ChangeRequestVersion], [BundleHash])
            VALUES (NEWID(), N'{AuditEntry.ChangeRequestSubmitted}', {owner}, SYSUTCDATETIME(), {request}, 1, '{Hash}');
            """,
            other,
            submission))
        {
            await insert.ExecuteNonQueryAsync(TestContext.CancellationToken);
        }

        int otherSession;
        await using (var session = new SqlCommand("SELECT @@SPID;", other, submission))
        {
            otherSession = Convert.ToInt32(await session.ExecuteScalarAsync(TestContext.CancellationToken), CultureInfo.InvariantCulture);
        }

        var deleting = DeleteExpiredAsync(linked.ConversationId, Retention);
        await WaitUntilBlockedByAsync(connectionString, otherSession);
        await submission.CommitAsync(TestContext.CancellationToken);

        Assert.AreEqual(0, await deleting);
        Assert.AreEqual("1,1,1,1,1,1", string.Join(',', await CountsAsync(linked.ConversationId)));
    }

    // The insert-only list the architecture test checks in code is the list the database denies, and nothing else is denied but
    // DELETE on the daily cap's counter, whose only change is its conditional UPDATE (docs/23 §4.4).
    [TestMethod]
    public async Task TheRuntimeRoleIsDeniedUpdateAndDeleteOnExactlyTheInsertOnlyEntitiesTables()
    {
        await MigrateAsync();

        var expected = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(string.Join(
            ',',
            InsertOnlyEntities.Types.Select(t => $"{db.Model.FindEntityType(t)!.GetTableName()}:DELETE+UPDATE").Append("ReviewChainStarts:DELETE").Order(StringComparer.Ordinal))));
        var denied = await ScalarAsync<string>(
            $"""
            SELECT STRING_AGG(CONCAT(t.[Name], N':', t.[Permissions]), N',') AS [Value]
            FROM (
                SELECT OBJECT_NAME(p.[major_id]) AS [Name], STRING_AGG(p.[permission_name], N'+') WITHIN GROUP (ORDER BY p.[permission_name]) AS [Permissions]
                FROM sys.database_permissions p
                WHERE p.[grantee_principal_id] = DATABASE_PRINCIPAL_ID(N'{RuntimeRole}') AND p.[state] = 'D' AND p.[class] = 1
                GROUP BY p.[major_id]) t
            """);

        Assert.AreEqual(expected, string.Join(',', denied.Split(',').Order(StringComparer.Ordinal)));
    }

    [TestMethod]
    public async Task AReadOverSqlStopsAtItsContentLimitAndTheNextPageGoesOn()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var seeded = await SeedConversationAsync(owner, Now);
        var half = (ConversationMessage.ReadMaxContentLength / 2) + 1;
        await InScopeAsync<PlatformDbContext>(async db =>
        {
            for (var sequence = 2; sequence <= 4; sequence++)
            {
                db.Add(ConversationMessage.Record(Guid.NewGuid(), seeded.ConversationId, sequence, MessageRole.Assistant, MessageOrigin.ModelResponse, new string('x', half), inContext: true, Now));
            }

            await db.SaveChangesAsync(TestContext.CancellationToken);
        });
        _user.UserId = owner;
        _user.Roles = [AppRoles.Requester];

        var first = await InScopeAsync<ConversationReads, ConversationDto>(r => r.GetAsync(seeded.PublicId, 0, TestContext.CancellationToken));
        var second = await InScopeAsync<ConversationReads, ConversationDto>(r => r.GetAsync(seeded.PublicId, first.Messages[^1].Sequence, TestContext.CancellationToken));
        var last = await InScopeAsync<ConversationReads, ConversationDto>(r => r.GetAsync(seeded.PublicId, second.Messages[^1].Sequence, TestContext.CancellationToken));

        Assert.AreEqual(
            "1,2|True;3|True;4|False",
            string.Join(';', new[] { first, second, last }.Select(p => $"{string.Join(',', p.Messages.Select(m => m.Sequence))}|{p.MoreMessages}")));
    }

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

        Assert.Fail("The retention procedure never waited on the submission: it read past it.");
    }
}
