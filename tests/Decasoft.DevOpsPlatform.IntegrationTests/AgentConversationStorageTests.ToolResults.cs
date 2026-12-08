using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// DOP-200's migration: the ToolResults message names the assistant message it answers, once.
public sealed partial class AgentConversationStorageTests
{
    private const string BeforeToolResultsMigration = "20261208195538_AgentTurnLeases";
    private const string ToolResultsMigration = "AgentToolResultsMessage";

    [TestMethod]
    public async Task TheToolResultsMigrationAppliesAsASqlScriptOverStoredMessages()
    {
        await MigrateAsync(BeforeToolResultsMigration);
        var owner = await RegisterAsync();
        var conversationId = await RawScalarAsync($"{ConversationSql(owner, "NEWID()")} SELECT CAST(SCOPE_IDENTITY() AS int);", asProbe: false);
        await SqlAsync(MessageSql(conversationId, "NEWID()", 1));
        var script = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.GetService<IMigrator>().GenerateScript(BeforeToolResultsMigration, ToolResultsMigration)));
        var connectionString = await InScopeAsync<PlatformDbContext, string>(db => Task.FromResult(db.Database.GetConnectionString()!));

        await MigrationScript.RunAsSqlcmdAsync(connectionString, script, TestContext.CancellationToken);

        Assert.IsTrue(
            (await InScopeAsync<PlatformDbContext, IEnumerable<string>>(db => db.Database.GetAppliedMigrationsAsync(TestContext.CancellationToken))).Last().EndsWith($"_{ToolResultsMigration}", StringComparison.Ordinal),
            "The script recorded the migration as applied.");
        Assert.AreEqual(1, await ScalarAsync<int>($"SELECT COUNT(*) AS [Value] FROM [ConversationMessages] WHERE [ConversationId] = {conversationId} AND [ForAssistantSequence] IS NULL"));
        Assert.AreEqual(1, await ScalarAsync<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.check_constraints WHERE [name] = N'CK_ConversationMessages_ForAssistantSequence' AND [is_not_trusted] = 0 AND [is_disabled] = 0"),
            "The check validated against the rows already there.");
    }

    [TestMethod]
    public async Task ASecondToolResultsMessageForTheSameAssistantSequenceIsRefusedByTheUniqueIndex()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var conversationId = await RawScalarAsync($"{ConversationSql(owner, "NEWID()")} SELECT CAST(SCOPE_IDENTITY() AS int);", asProbe: false);
        await SqlAsync(ToolResultsSql(conversationId, sequence: 3, forAssistantSequence: 2));

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => SqlAsync(ToolResultsSql(conversationId, sequence: 4, forAssistantSequence: 2)));

        Assert.AreEqual(DuplicateKey, error.Number);
        Assert.Contains("UX_ConversationMessages_ConversationId_ForAssistantSequence", error.Message, StringComparison.Ordinal);
    }

    private static string ToolResultsSql(int conversationId, int sequence, int forAssistantSequence) =>
        "INSERT INTO [ConversationMessages] ([CreationKey], [ConversationId], [Sequence], [Role], [Origin], [ContentJson], [ContentSha256], [InContext], [CreatedAtUtc], [ForAssistantSequence]) "
        + $"VALUES (NEWID(), {conversationId}, {sequence}, N'User', N'ToolResults', N'[]', HASHBYTES('SHA2_256', '[]'), 1, SYSUTCDATETIME(), {forAssistantSequence});";
}
