using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// DOP-198's migration: the turn keeps who sent it, and a model call's cost may be not yet priced.
public sealed partial class AgentConversationStorageTests
{
    private const string BeforeLeasesMigration = "20261208182034_PreviewNotFinished";
    private const string LeasesMigration = "AgentTurnLeases";

    [TestMethod]
    public async Task TheLeasesMigrationAppliesAsASqlScriptOverATurnAndAPricedCall()
    {
        await MigrateAsync(BeforeLeasesMigration);
        var owner = await RegisterAsync();
        var conversationId = await RawScalarAsync($"{ConversationSql(owner, "NEWID()")} SELECT CAST(SCOPE_IDENTITY() AS int);", asProbe: false);
        var turnId = await RawScalarAsync($"{TurnSql(conversationId, "Completed")} SELECT CAST(SCOPE_IDENTITY() AS int);", asProbe: false);
        await SqlAsync(CostedModelCallSql(turnId, sequence: 1, settledMicroUsd: "1234"));
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(BeforeLeasesMigration, LeasesMigration)));
        var connectionString = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.Database.GetConnectionString()!));

        await MigrationScript.RunAsSqlcmdAsync(connectionString, script, TestContext.CancellationToken);

        Assert.IsTrue(
            (await InScopeAsync<PlatformDbContext, IEnumerable<string>>(db => db.Database.GetAppliedMigrationsAsync(TestContext.CancellationToken))).Last().EndsWith($"_{LeasesMigration}", StringComparison.Ordinal),
            "The script recorded the migration as applied.");
        Assert.AreEqual("0|", await ScalarAsync<string>($"SELECT CONCAT([SenderRoles], N'|', [SenderSessionIssuedAtUtc]) AS [Value] FROM [AgentTurns] WHERE [Id] = {turnId}"));
        Assert.AreEqual(1234L, await ScalarAsync<long>($"SELECT [SettledMicroUsd] AS [Value] FROM [AgentModelCalls] WHERE [TurnId] = {turnId}"));
        Assert.AreEqual(2, await ScalarAsync<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.check_constraints WHERE [name] IN (N'CK_AgentTurns_SenderRoles', N'CK_AgentModelCalls_Amounts') AND [is_not_trusted] = 0 AND [is_disabled] = 0"),
            "Both checks validated against the rows already there.");
        await SqlAsync(CostedModelCallSql(turnId, sequence: 2, settledMicroUsd: "NULL"));
        var negative = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(CostedModelCallSql(turnId, sequence: 3, settledMicroUsd: "-1")));
        var roles = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync($"UPDATE [AgentTurns] SET [SenderRoles] = 32 WHERE [Id] = {turnId}"));
        Assert.AreEqual($"{ConstraintRefused}|{ConstraintRefused}", $"{negative.Number}|{roles.Number}");
    }

    [TestMethod]
    public async Task TheLeasesMigrationDoesNotComeDownWhileAModelCallHasNoSettledCost()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var conversationId = await RawScalarAsync($"{ConversationSql(owner, "NEWID()")} SELECT CAST(SCOPE_IDENTITY() AS int);", asProbe: false);
        var turnId = await RawScalarAsync($"{TurnSql(conversationId, "Completed")} SELECT CAST(SCOPE_IDENTITY() AS int);", asProbe: false);
        await SqlAsync(CostedModelCallSql(turnId, sequence: 1, settledMicroUsd: "NULL"));

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => MigrateAsync(BeforeLeasesMigration));

        Assert.AreEqual(Thrown, error.Number);
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM sys.columns WHERE [object_id] = OBJECT_ID(N'dbo.AgentTurns') AND [name] = N'SenderRoles'"));
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT COUNT(*) AS [Value] FROM [AgentModelCalls] WHERE [SettledMicroUsd] IS NULL"));
    }

    private static string CostedModelCallSql(int turnId, int sequence, string settledMicroUsd) =>
        "INSERT INTO [AgentModelCalls] ([TurnId], [Sequence], [Attempt], [CacheReadTokens], [CacheWriteTokens], [SettledMicroUsd], [CompletedAtUtc]) "
        + $"VALUES ({turnId}, {sequence}, 1, 0, 0, {settledMicroUsd}, SYSUTCDATETIME());";
}
