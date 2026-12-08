using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

public sealed partial class AgentConversationStorageTests
{
    private const string SeededToolUseId = "toolu_01";
    private const int Retention = 365;

    private static readonly string[] ConversationTables = ["Conversations", "ConversationMessages", "AgentTurns", "AgentModelCalls", "AgentToolCallStarts", "AgentToolCallResults"];

    [TestMethod]
    public async Task RetentionDeletesAnEligibleConversationWithEveryRowOfItAndKeepsItsLedgerRows()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var expired = await SeedConversationAsync(owner, Now.AddDays(-Retention - 1));
        var recent = await SeedConversationAsync(owner, Now.AddDays(-Retention + 1));
        var ledgerBefore = await LedgerAsync();

        var deleted = await DeleteExpiredAsync(expired.ConversationId, Retention);

        Assert.AreEqual(1, deleted);
        Assert.AreEqual("0,0,0,0,0,0", string.Join(',', await CountsAsync(expired.ConversationId)));
        Assert.AreEqual("1,1,1,1,1,1", string.Join(',', await CountsAsync(recent.ConversationId)), "A conversation inside the retention stays whole.");
        Assert.AreEqual(ledgerBefore, await LedgerAsync(), "The audit ledger keeps the deleted conversation's entries.");
        Assert.AreEqual(1, await ScalarAsync<int>($"SELECT COUNT(*) AS [Value] FROM [PromptVersions] WHERE [PromptVersion] = '{Hash}'"), "Prompt versions are not the conversation's.");
    }

    [TestMethod]
    [DataRow("Queued")]
    [DataRow("Running")]
    public async Task RetentionKeepsAConversationWithAQueuedOrRunningTurn(string status)
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var busy = await SeedConversationAsync(owner, Now.AddDays(-Retention - 30), turnStatus: status);

        var listed = await ListEligibleAsync();
        var deleted = await DeleteExpiredAsync(busy.ConversationId, Retention);

        Assert.IsEmpty(listed);
        Assert.AreEqual(0, deleted);
        Assert.AreEqual("1,1,1,1,1,1", string.Join(',', await CountsAsync(busy.ConversationId)));
    }

    [TestMethod]
    public async Task RetentionKeepsAConversationWhoseDraftRequestWasSubmittedAndDeletesOneWhoseRequestWasNot()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var submittedRequest = await SeedChangeRequestAsync(owner, "data1");
        var draftOnlyRequest = await SeedChangeRequestAsync(owner, "data2");
        await SqlAsync(
            $"""
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [ActorUserId], [OccurredAtUtc], [ChangeRequestId], [ChangeRequestVersion], [BundleHash])
            VALUES (NEWID(), N'{AuditEntry.ChangeRequestSubmitted}', {owner}, '2026-11-01T09:00:00+00:00', {submittedRequest}, 1, '{Hash}');
            """);
        var linked = await SeedConversationAsync(owner, Now.AddDays(-Retention - 30), draftRequestId: submittedRequest);
        var unlinked = await SeedConversationAsync(owner, Now.AddDays(-Retention - 30), draftRequestId: draftOnlyRequest);

        var listed = await ListEligibleAsync();
        var keptLinked = await DeleteExpiredAsync(linked.ConversationId, Retention);
        var deletedUnlinked = await DeleteExpiredAsync(unlinked.ConversationId, Retention);

        Assert.AreEqual($"{unlinked.ConversationId}", string.Join(',', listed));
        Assert.AreEqual("0|1", $"{keptLinked}|{deletedUnlinked}");
        Assert.AreEqual(1, await CountAsync("Conversations", linked.ConversationId));
    }

    [TestMethod]
    [DataRow(Conversation.MinimumRetentionDays - 1)]
    [DataRow(0)]
    [DataRow(-30)]
    public async Task TheProcedureRefusesARetentionUnderNinetyDays(int retentionDays)
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var old = await SeedConversationAsync(owner, Now.AddDays(-1000));

        var error = await Assert.ThrowsExactlyAsync<SqlException>(() => InScopeAsync<IConversationRepository, int>(
            r => r.DeleteExpiredAsync(old.ConversationId, retentionDays, Now, TestContext.CancellationToken)));

        Assert.AreEqual(Thrown, error.Number);
        Assert.AreEqual("1,1,1,1,1,1", string.Join(',', await CountsAsync(old.ConversationId)));
    }

    // The 90-day minimum counts from the caller's time, so a caller far ahead of the database clock could delete young transcripts.
    [TestMethod]
    public async Task TheProcedureRefusesATimeMoreThanFiveMinutesAheadOfTheDatabaseClock()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var young = await SeedConversationAsync(owner, Now);

        var farAhead = await Assert.ThrowsExactlyAsync<SqlException>(() => ProcedureAtAsync(young.ConversationId, "DATEADD(day, 1000, SYSUTCDATETIME())"));
        var justOver = await Assert.ThrowsExactlyAsync<SqlException>(() => ProcedureAtAsync(young.ConversationId, "DATEADD(second, 330, SYSUTCDATETIME())"));
        var slightlyAhead = await ProcedureAtAsync(young.ConversationId, "DATEADD(minute, 4, SYSUTCDATETIME())");
        var behind = await ProcedureAtAsync(young.ConversationId, "DATEADD(hour, -2, SYSUTCDATETIME())");

        Assert.AreEqual($"{Thrown}|{Thrown}", $"{farAhead.Number}|{justOver.Number}");
        Assert.AreEqual("0|0", $"{slightlyAhead}|{behind}", "Within the tolerance, or behind the clock, the time is used; the conversation is too young.");
        Assert.AreEqual("1,1,1,1,1,1", string.Join(',', await CountsAsync(young.ConversationId)));
    }

    [TestMethod]
    public async Task ARetentionDeleteWhoseAnswerWasLostIsRunAgainAndReportsOnlyWhatTheRetryDeleted()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var expired = await SeedConversationAsync(owner, Now.AddDays(-Retention - 1));

        _commits.LoseNextAnswer(CommandSource.ExecuteSqlRaw);
        var deleted = await DeleteExpiredAsync(expired.ConversationId, Retention);

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual(0, deleted, "The first run deleted it; the retried procedure found nothing more.");
        Assert.AreEqual("0,0,0,0,0,0", string.Join(',', await CountsAsync(expired.ConversationId)));
    }

    [TestMethod]
    public async Task RetentionCandidatesComeInIdOrderAfterTheKeyAndAtMostTheCap()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var ids = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            ids.Add((await SeedConversationAsync(owner, Now.AddDays(-Retention - 1 - i))).ConversationId);
        }

        var page = await InScopeAsync<TranscriptRetention, IReadOnlyList<int>>(r => r.ListEligibleAsync(ids[0], Retention, 2, TestContext.CancellationToken));

        Assert.AreEqual($"{ids[1]},{ids[2]}", string.Join(',', page));
    }

    // The projections translate to SQL, and the owner filter is the repository's.
    [TestMethod]
    public async Task TheOwnerReadsTheirConversationOverSqlAndAnAdminWhoIsNotTheOwnerFindsNothing()
    {
        await MigrateAsync();
        var owner = await RegisterAsync();
        var admin = await RegisterAsync();
        var seeded = await SeedConversationAsync(owner, Now);

        _user.UserId = owner;
        _user.Roles = [AppRoles.Requester];
        var read = await InScopeAsync<ConversationReads, ConversationDto>(r => r.GetAsync(seeded.PublicId, 0, TestContext.CancellationToken));
        _user.UserId = admin;
        _user.Roles = [AppRoles.Admin];
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => InScopeAsync<ConversationReads, ConversationDto>(r => r.GetAsync(seeded.PublicId, 0, TestContext.CancellationToken)));

        Assert.AreEqual($"{seeded.PublicId}|{ConversationStatus.Open}|1|{MessageRole.User}|False", $"{read.PublicId}|{read.Status}|{read.Messages.Count}|{read.Messages[0].Role}|{read.MoreMessages}");
        Assert.AreEqual(ConversationErrorCodes.NotFound, refused.Code);
    }

    private Task<int> DeleteExpiredAsync(int conversationId, int retentionDays) =>
        InScopeAsync<TranscriptRetention, int>(r => r.DeleteAsync(conversationId, retentionDays, TestContext.CancellationToken));

    private Task<int> ProcedureAtAsync(int conversationId, string nowUtcExpression) =>
        RawScalarAsync(
            $"""
            DECLARE @Deleted int, @NowUtc datetimeoffset = {nowUtcExpression};
            EXEC dbo.DeleteExpiredConversation @ConversationId = {conversationId}, @RetentionDays = {Conversation.MinimumRetentionDays}, @NowUtc = @NowUtc, @Deleted = @Deleted OUTPUT;
            SELECT @Deleted;
            """,
            asProbe: false);

    private Task<IReadOnlyList<int>> ListEligibleAsync() =>
        InScopeAsync<TranscriptRetention, IReadOnlyList<int>>(r => r.ListEligibleAsync(0, Retention, Conversation.RetentionListMaxCount, TestContext.CancellationToken));

    private async Task<List<int>> CountsAsync(int conversationId)
    {
        var counts = new List<int>();
        foreach (var table in ConversationTables)
        {
            counts.Add(await CountAsync(table, conversationId));
        }

        return counts;
    }

    /// <summary>A conversation with one row in each of its tables, written through the domain's factories, and a ledger row naming it.</summary>
    private async Task<(int ConversationId, int TurnId, Guid PublicId)> SeedConversationAsync(int owner, DateTimeOffset lastActivityUtc, string turnStatus = "Completed", int? draftRequestId = null)
    {
        var ct = TestContext.CancellationToken;
        var conversation = Conversation.Start(Guid.NewGuid(), owner, lastActivityUtc);
        await InScopeAsync<PlatformDbContext>(async db =>
        {
            db.Add(conversation);
            await db.SaveChangesAsync(ct);
        });
        var turn = AgentTurn.QueueChat(Guid.NewGuid(), conversation.Id, lastActivityUtc.AddMinutes(5), lastActivityUtc);
        await InScopeAsync<PlatformDbContext>(async db =>
        {
            db.Add(ConversationMessage.Record(Guid.NewGuid(), conversation.Id, 1, MessageRole.User, MessageOrigin.UserTyped, "[{\"type\":\"text\",\"text\":\"hi\"}]", inContext: true, lastActivityUtc));
            db.Add(turn);
            await db.SaveChangesAsync(ct);
            db.Add(AgentModelCall.Record(turn.Id, 1, 1, "end_turn", "claude-opus-5-5", "{}", 0, 0, 40_000, null, lastActivityUtc));
            db.Add(AgentToolCallStart.Record(conversation.Id, SeededToolUseId, turn.Id, "projects_list_mine_v1", "{}", lastActivityUtc));
            db.Add(AgentToolCallResult.Record(conversation.Id, SeededToolUseId, "{\"projects\":[]}", isError: false, code: null, lastActivityUtc));
            if (!await db.Set<AgentPromptVersion>().AnyAsync(ct))
            {
                db.Add(AgentPromptVersion.Register(Hash, "Chat", 2048, "claude-opus-5"));
            }

            await db.SaveChangesAsync(ct);
        });
        await SqlAsync(
            $"""
            UPDATE [AgentTurns] SET [Status] = N'{turnStatus}' WHERE [Id] = {turn.Id};
            UPDATE [Conversations] SET [DraftChangeRequestId] = {(draftRequestId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "NULL")} WHERE [Id] = {conversation.Id};
            INSERT INTO [AuditEntries] ([CreationKey], [Action], [OccurredAtUtc], [ConversationId], [AgentTurnId], [AgentTurnAttempt], [ToolUseId], [ToolName])
            VALUES (NEWID(), N'agent.tool_call.started', SYSUTCDATETIME(), {conversation.Id}, {turn.Id}, 1, '{SeededToolUseId}', 'projects_list_mine_v1');
            """);
        return (conversation.Id, turn.Id, conversation.PublicId);
    }

    // The request's own rows are not this test's subject; the least a request needs is a project and an environment.
    private async Task<int> SeedChangeRequestAsync(int owner, string stack) =>
        await RawScalarAsync(
            $"""
            DECLARE @project int, @environment int;
            INSERT INTO [Projects] ([CreationKey], [Key], [Name], [NameKey], [CreatedAtUtc], [CreatedByUserId], [Version])
            VALUES (NEWID(), N'p{stack}', N'P {stack}', UPPER(N'P {stack}'), SYSDATETIMEOFFSET(), {owner}, 0);
            SET @project = SCOPE_IDENTITY();
            INSERT INTO [Environments] ([CreationKey], [ProjectId], [Name], [Kind], [IsProduction], [SubscriptionId], [ResourceGroup], [ResourceGroupKey], [CreatedAtUtc], [CreatedByUserId], [Version])
            VALUES (NEWID(), @project, N'dev', N'Dev', 0, NEWID(), N'rg-{stack}', N'RG-{stack.ToUpperInvariant()}', SYSDATETIMEOFFSET(), {owner}, 0);
            SET @environment = SCOPE_IDENTITY();
            INSERT INTO [ChangeRequests] ([CreationKey], [ProjectId], [EnvironmentId], [RequesterUserId], [Origin], [StackName], [StackKey], [Status], [VersionCount], [CreatedAtUtc], [CreatedByUserId], [Version])
            VALUES (NEWID(), @project, @environment, {owner}, N'Form', N'{stack}', N'{stack}', N'Draft', 0, SYSDATETIMEOFFSET(), {owner}, 0);
            SELECT CAST(SCOPE_IDENTITY() AS int);
            """,
            asProbe: false);
}
