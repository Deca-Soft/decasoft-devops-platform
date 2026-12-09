using System.Net;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// A draft tool's domain change and its result row commit in one transaction (docs/23 §4.1 step 10, DOP-162 done-when 6).
public sealed partial class AgentTurnApiTests
{
    [TestMethod]
    public async Task ADraftToolsChangeCommitsWithItsResultRowAndARepeatedCallAppliesItOnce()
    {
        await using var run = await StartTurnAsync(services => services.AddAgentTool<RacingDraftTool, NoInput>());
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", RacingDraftTool.ToolName, new { })));

        using var answered = await run.ToolCallAsync("toolu_01");
        using var again = await run.ToolCallAsync("toolu_01");

        Assert.AreEqual($"{HttpStatusCode.OK}|{await BodyAsync(answered)}", $"{again.StatusCode}|{await BodyAsync(again)}");
        Assert.AreEqual("1|1|1", await DraftRowsAsync());

        using var reserved = await run.ReserveAsync(2, afterSequence: 2);
        using var asksAgain = await run.CompleteAsync(2, Assistant(ToolUse("toolu_02", DraftsGetTool.ToolName, new { })));
        using var read = await run.ToolCallAsync("toolu_02");
        using var state = JsonDocument.Parse((await JsonAsync(read)).GetProperty("content").GetString()!);
        Assert.AreEqual("1|stdata01|assistant|A test.", string.Join('|',
            state.RootElement.GetProperty("draftVersion"),
            state.RootElement.GetProperty("draft").GetProperty("parameters")[0].GetProperty("value"),
            state.RootElement.GetProperty("draft").GetProperty("parameters")[0].GetProperty("provenance"),
            state.RootElement.GetProperty("draft").GetProperty("writtenByAssistant").GetProperty("summary")));
    }

    [TestMethod]
    public async Task WhenTheResultRowLosesARaceTheDraftChangeRollsBackWithItAndTheWinnersResultIsReturned()
    {
        await using var run = await StartTurnAsync(services => services.AddAgentTool<RacingDraftTool, NoInput>().AddSingleton(new DraftRace { Racing = true }));
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", RacingDraftTool.ToolName, new { })));

        using var answered = await run.ToolCallAsync("toolu_01");

        Assert.AreEqual(RacingDraftTool.WinnerContent, (await JsonAsync(answered)).GetProperty("content").GetString());
        Assert.AreEqual("0|1|0", await DraftRowsAsync(), "The draft is unchanged, one result row (the winner's) and no completed row of the loser.");
    }

    // Draft version, result rows, completed ledger rows.
    private Task<string> DraftRowsAsync() => InDatabaseAsync(async db =>
        $"{await db.Set<Conversation>().Select(c => c.DraftVersion).SingleAsync(TestContext.CancellationToken)}"
        + $"|{await db.Set<AgentToolCallResult>().CountAsync(TestContext.CancellationToken)}"
        + $"|{await db.Set<AuditEntry>().CountAsync(a => a.Action == AgentAuditEntries.ToolCallCompletedAction, TestContext.CancellationToken)}");

    private sealed class DraftRace
    {
        public bool Racing { get; init; }
    }

    // Proposes on the conversation, then, when racing, another request stores the call's result first and commits.
    private sealed class RacingDraftTool(PlatformDbContext db, IServiceScopeFactory scopes, IServiceProvider services) : ConversationTool<NoInput>, IAgentDraftTool, IAgentToolDescription
    {
        public const string WinnerContent = """{"winner":true}""";

        public static string ToolName => "drafts_race_v1";

        public static AppAction ToolAction => AppAction.ProposeDraft;

        public static string ToolDescription => "A test tool.";

        public override string Name => ToolName;

        public override AppAction Action => ToolAction;

        public async Task<object> WriteAsync(object prepared, ToolScope scope, CancellationToken cancellationToken)
        {
            var conversation = await db.Set<Conversation>().AsTracking().SingleAsync(c => c.Id == scope.ConversationId, cancellationToken);
            conversation.ProposeDraft(
                conversation.DraftVersion,
                new DraftProposal("storage-private", 1, 1, 1, "billing", "dev", false, [new DraftParameter("accountName", "stdata01", DraftValueSource.Assistant)], [], "A test.", []),
                DateTimeOffset.UtcNow);
            if (services.GetService<DraftRace>() is { Racing: true })
            {
                using var other = scopes.CreateScope();
                var otherDb = other.ServiceProvider.GetRequiredService<PlatformDbContext>();
                otherDb.Add(AgentToolCallResult.Record(scope.ConversationId, "toolu_01", WinnerContent, isError: false, code: null, DateTimeOffset.UtcNow));
                await otherDb.SaveChangesAsync(cancellationToken);
            }

            return new { draftVersion = conversation.DraftVersion };
        }

        protected override Task<object> RunAsync(NoInput input, ToolScope scope, CancellationToken cancellationToken) => Task.FromResult<object>(scope);
    }
}
