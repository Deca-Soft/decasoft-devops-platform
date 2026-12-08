using System.Net;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The tool-call endpoint (docs/23 §4.1 steps 2 to 11, §6.1 "Stopped turns"), scripted as the Agents host would call it.
public sealed partial class AgentTurnApiTests
{
    private static readonly string Projects = ProjectsListMineTool.ToolName;
    private static readonly string Blueprints = BlueprintsListTool.ToolName;

    [TestMethod]
    public async Task OneWholeTurnStoresTheUserMessageBothAssistantMessagesAndOneToolResultsMessageInOrder()
    {
        await using var run = await StartTurnAsync();
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", Projects, new { })));
        using var answered = await run.ToolCallAsync("toolu_01");
        using var reserved = await run.ReserveAsync(2, afterSequence: 2);
        using var replied = await run.CompleteAsync(2, Assistant(Text("You have no projects yet.")));

        using var finished = await run.PostAsync("finish", new { outcome = "Completed" });

        Assert.AreEqual($"{HttpStatusCode.OK}|False", $"{answered.StatusCode}|{(await JsonAsync(answered)).GetProperty("isError")}");
        Assert.AreEqual("3|User|ToolResults", Message(await JsonAsync(reserved)));
        Assert.AreEqual("1|User|UserTyped,2|Assistant|ModelResponse,3|User|ToolResults,4|Assistant|ModelResponse", string.Join(',', await OriginsAsync()));
        Assert.AreEqual($"{AgentTurnStatus.Completed}|", await TurnEndAsync(run.TurnId));
    }

    [TestMethod]
    public async Task AToolUseIdNotInTheLatestAssistantMessageIsRefusedAndWritesNoStartOrResult()
    {
        await using var run = await StartTurnAsync();
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", Projects, new { })));

        using var refused = await run.ToolCallAsync("toolu_99");

        Assert.AreEqual($"{HttpStatusCode.NotFound}|{AgentErrors.UnknownToolUse}", await CodeAsync(refused));
        Assert.AreEqual("0|0", await ToolRowsAsync());
        Assert.AreEqual($"{AgentAuditEntries.ToolCallDeniedAction}|unknown_tool_use", Assert.ContainsSingle(await LedgerAsync(AgentAuditEntries.ToolCallDeniedAction)));
    }

    [TestMethod]
    public async Task AToolUseIdAlreadyAnsweredByAStoredToolResultsMessageReturnsTheStoredResult()
    {
        await using var run = await StartTurnAsync();
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", Projects, new { })));
        using var answered = await run.ToolCallAsync("toolu_01");
        Assert.AreEqual("1|User|UserTyped,2|Assistant|ModelResponse,3|User|ToolResults", string.Join(',', await OriginsAsync()));

        using var again = await run.ToolCallAsync("toolu_01");
        using var never = await run.ToolCallAsync("toolu_99");

        Assert.AreEqual($"{HttpStatusCode.OK}|{await BodyAsync(answered)}", $"{again.StatusCode}|{await BodyAsync(again)}");
        Assert.AreEqual($"{HttpStatusCode.NotFound}|{AgentErrors.UnknownToolUse}", await CodeAsync(never));
        Assert.AreEqual("1|1", await ToolRowsAsync());
    }

    [TestMethod]
    public async Task AnUnknownToolNameWritesAStartAnErrorResultAndADenialButNoStarted()
    {
        await using var run = await StartTurnAsync();
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", "inventory_peek_v1", new { })));

        using var denied = await run.ToolCallAsync("toolu_01");

        Assert.AreEqual($"{HttpStatusCode.OK}|True", $"{denied.StatusCode}|{(await JsonAsync(denied)).GetProperty("isError")}");
        Assert.AreEqual("1|1", await ToolRowsAsync());
        Assert.AreEqual($"{AgentAuditEntries.ToolCallDeniedAction}|unknown_tool", Assert.ContainsSingle(await LedgerAsync(AgentAuditEntries.ToolCallDeniedAction)));
        Assert.IsEmpty(await LedgerAsync(AgentAuditEntries.ToolCallStartedAction));
    }

    [TestMethod]
    public async Task AViewersTicketCallingProjectsListMineIsDeniedAsForbidden()
    {
        await using var run = await StartTurnAsync(queuedAs: UserRoles.Viewer);
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", Projects, new { })));

        using var denied = await run.ToolCallAsync("toolu_01");

        Assert.Contains(AuthErrorCodes.Forbidden, (await JsonAsync(denied)).GetProperty("content").GetString()!, StringComparison.Ordinal);
        Assert.AreEqual($"{AgentAuditEntries.ToolCallDeniedAction}|forbidden", Assert.ContainsSingle(await LedgerAsync(AgentAuditEntries.ToolCallDeniedAction)));
    }

    [TestMethod]
    public async Task TheStartedRowIsCommittedBeforeTheToolRuns()
    {
        await using var run = await StartTurnAsync(services => services.AddAgentTool<ProbeTool, NoInput>());
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", ProbeTool.ToolName, new { })));

        using var answered = await run.ToolCallAsync("toolu_01");

        Assert.AreEqual("""{"startedRows":1}""", (await JsonAsync(answered)).GetProperty("content").GetString());
    }

    [TestMethod]
    public async Task TheCompletedRowAndTheResultRowAreCommittedBeforeTheAnswerReturns()
    {
        await using var run = await StartTurnAsync();
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", Projects, new { }), ToolUse("toolu_02", Blueprints, new { })));

        using var answered = await run.ToolCallAsync("toolu_01");

        Assert.AreEqual(HttpStatusCode.OK, answered.StatusCode);
        Assert.AreEqual("1|1", await ToolRowsAsync());
        Assert.AreEqual($"{AgentAuditEntries.ToolCallCompletedAction}|ok", Assert.ContainsSingle(await LedgerAsync(AgentAuditEntries.ToolCallCompletedAction)));
    }

    [TestMethod]
    public async Task ARepeatedToolUseIdReturnsTheFirstResult()
    {
        await using var run = await StartTurnAsync();
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", Blueprints, new { }), ToolUse("toolu_02", Projects, new { })));

        using var first = await run.ToolCallAsync("toolu_01");
        using var again = await run.ToolCallAsync("toolu_01");

        Assert.AreEqual(await BodyAsync(first), await BodyAsync(again));
        Assert.AreEqual("1|1", await ToolRowsAsync());
    }

    [TestMethod]
    public async Task ARepeatedDeniedToolUseIdReturnsTheFirstDenialEvenAfterVisibilityChanged()
    {
        var visibility = new ProbeVisibility { Visible = false };
        await using var run = await StartTurnAsync(services => services.AddSingleton(visibility).AddAgentTool<ProbeTool, NoInput>());
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", ProbeTool.ToolName, new { }), ToolUse("toolu_02", Projects, new { })));

        using var denied = await run.ToolCallAsync("toolu_01");
        visibility.Visible = true;
        using var again = await run.ToolCallAsync("toolu_01");

        Assert.Contains(AgentErrors.ToolNotFound, await BodyAsync(denied), StringComparison.Ordinal);
        Assert.AreEqual(await BodyAsync(denied), await BodyAsync(again));
        Assert.IsEmpty(await LedgerAsync(AgentAuditEntries.ToolCallStartedAction));
    }

    [TestMethod]
    public async Task TwoCallsAtOnceWithTheSameToolUseIdLeaveOneResultAndOneCompletedRow()
    {
        await using var run = await StartTurnAsync();
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", Blueprints, new { }), ToolUse("toolu_02", Projects, new { })));

        var answers = await Task.WhenAll(run.ToolCallAsync("toolu_01"), run.ToolCallAsync("toolu_01"));

        Assert.AreEqual($"{HttpStatusCode.OK}|{HttpStatusCode.OK}", $"{answers[0].StatusCode}|{answers[1].StatusCode}");
        Assert.AreEqual("1|1", await ToolRowsAsync());
        Assert.HasCount(1, await LedgerAsync(AgentAuditEntries.ToolCallCompletedAction));
    }

    [TestMethod]
    public async Task AStep10AfterTheTurnWasClosedIsFencedOutAndStoresNothing()
    {
        await using var run = await StartTurnAsync(services => services.AddAgentTool<ClosingTool, NoInput>());
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", ClosingTool.ToolName, new { })));

        using var fenced = await run.ToolCallAsync("toolu_01");

        Assert.AreEqual($"{HttpStatusCode.Conflict}|{AgentErrors.LeaseLost}", await CodeAsync(fenced));
        Assert.AreEqual("1|0", await ToolRowsAsync(), "The start stays; no result was stored.");
        Assert.IsEmpty(await LedgerAsync(AgentAuditEntries.ToolCallCompletedAction));
    }

    [TestMethod]
    public async Task AClosingAfterAStep10UsesThatCallsResultAndHoldsOneToolResultPerId()
    {
        await using var run = await StartTurnAsync();
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", Blueprints, new { }), ToolUse("toolu_02", Projects, new { })));
        using var answered = await run.ToolCallAsync("toolu_01");

        using var finished = await run.PostAsync("finish", new { outcome = "Failed", errorCode = "agent.busy" });

        var results = await ToolResultsOfAsync();
        Assert.AreEqual("toolu_01|False,toolu_02|True", string.Join(',', results.Select(r => $"{r.GetProperty("tool_use_id")}|{r.GetProperty("is_error")}")));
        Assert.AreEqual((await JsonAsync(answered)).GetProperty("content").GetString(), results[0].GetProperty("content").GetString());
    }

    [TestMethod]
    public async Task ATurnStoppedWithTwoPendingCallsGetsOneToolResultsMessageWithTwoNotRunResults()
    {
        await using var run = await StartTurnAsync();
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", Blueprints, new { }), ToolUse("toolu_02", Projects, new { })));

        using var finished = await run.PostAsync("finish", new { outcome = "Failed", errorCode = "agent.busy" });

        var results = await ToolResultsOfAsync();
        Assert.AreEqual("toolu_01|True,toolu_02|True", string.Join(',', results.Select(r => $"{r.GetProperty("tool_use_id")}|{r.GetProperty("is_error")}")));
        Assert.IsTrue(results.All(r => r.GetProperty("content").GetString()!.Contains(AgentToolResults.NotRunText, StringComparison.Ordinal)));
        Assert.AreEqual("2|2", await ToolRowsAsync());
    }

    [TestMethod]
    public async Task TheSeventeenthToolCallOfAMessageIsDeniedAsOverTheLimit()
    {
        await using var run = await StartTurnAsync();
        using var asked = await run.CompleteAsync(1, Assistant([.. Enumerable.Range(1, 17).Select(i => ToolUse($"toolu_{i:00}", Blueprints, new { }))]));
        for (var i = 1; i <= 16; i++)
        {
            using var answered = await run.ToolCallAsync($"toolu_{i:00}");
            Assert.AreEqual("False", $"{(await JsonAsync(answered)).GetProperty("isError")}", $"call {i}");
        }

        using var refused = await run.ToolCallAsync("toolu_17");

        var answer = await JsonAsync(refused);
        Assert.AreEqual("True", $"{answer.GetProperty("isError")}");
        Assert.Contains(AgentErrors.LimitRefused, answer.GetProperty("content").GetString()!, StringComparison.Ordinal);
        Assert.AreEqual($"{AgentAuditEntries.ToolCallDeniedAction}|limit", Assert.ContainsSingle(await LedgerAsync(AgentAuditEntries.ToolCallDeniedAction)));
    }

    [TestMethod]
    public async Task AToolThatRunsPastTheToolTimeoutReturnsAnErrorWithAStableCodeAndWritesFailed()
    {
        await using var run = await StartTurnAsync(services => services.AddAgentTool<HangingTool, NoInput>());
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", HangingTool.ToolName, new { })));

        var call = run.ToolCallAsync("toolu_01");
        while (!call.IsCompleted)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.CancellationToken);
            _time.Advance(TimeSpan.FromSeconds(16));
        }

        using var timedOut = await call;
        var answer = await JsonAsync(timedOut);
        Assert.AreEqual("True", $"{answer.GetProperty("isError")}");
        Assert.Contains(AgentErrors.ToolTimedOut, answer.GetProperty("content").GetString()!, StringComparison.Ordinal);
        Assert.AreEqual($"{AgentAuditEntries.ToolCallFailedAction}|{AgentErrors.ToolTimedOut}", Assert.ContainsSingle(await LedgerAsync(AgentAuditEntries.ToolCallFailedAction)));
    }

    [TestMethod]
    public async Task AToolCallRenewsTheTurnsLeaseBeforeItRuns()
    {
        await using var run = await StartTurnAsync(services => services.AddAgentTool<ProbeTool, NoInput>());
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", ProbeTool.ToolName, new { })));
        _time.Advance(TimeSpan.FromSeconds(100));

        using var answered = await run.ToolCallAsync("toolu_01");

        Assert.AreEqual(HttpStatusCode.OK, answered.StatusCode);
        Assert.AreEqual(_time.GetUtcNow().AddSeconds(210), ProbeTool.LeaseSeen, "The tool saw the lease already renewed.");
    }

    [TestMethod]
    public async Task AToolCallWithAnExpiredLeaseIsRefusedAndWritesNoStartResultOrLedgerRow()
    {
        await using var run = await StartTurnAsync();
        using var asked = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", Projects, new { })));
        _time.Advance(TimeSpan.FromSeconds(211));

        using var refused = await run.ToolCallAsync("toolu_01");

        Assert.AreEqual($"{HttpStatusCode.Conflict}|{AgentErrors.LeaseExpired}", await CodeAsync(refused));
        Assert.AreEqual("0|0", await ToolRowsAsync());
        Assert.IsEmpty(await InDatabaseAsync(db => db.Set<AuditEntry>().Where(a => a.ToolUseId != null).Select(a => a.Id).ToListAsync(TestContext.CancellationToken)));
    }

    private Task<string> ToolRowsAsync() =>
        InDatabaseAsync(async db => $"{await db.Set<AgentToolCallStart>().CountAsync(TestContext.CancellationToken)}|{await db.Set<AgentToolCallResult>().CountAsync(TestContext.CancellationToken)}");

    private Task<List<string>> OriginsAsync() =>
        InDatabaseAsync(async db => (await db.Set<ConversationMessage>().OrderBy(m => m.Sequence).Select(m => new { m.Sequence, m.Role, m.Origin }).ToListAsync(TestContext.CancellationToken))
            .ConvertAll(m => $"{m.Sequence}|{m.Role}|{m.Origin}"));

    private async Task<List<JsonElement>> ToolResultsOfAsync()
    {
        var content = Assert.ContainsSingle(await InDatabaseAsync(db => db.Set<ConversationMessage>().Where(m => m.Origin == MessageOrigin.ToolResults).Select(m => m.ContentJson).ToListAsync(TestContext.CancellationToken)));
        return [.. JsonDocument.Parse(content).RootElement.Clone().EnumerateArray()];
    }

    internal sealed class ProbeVisibility
    {
        public bool Visible { get; set; } = true;
    }

    // Reads, while it runs, what step 7 committed and the lease it runs under.
    private sealed class ProbeTool(PlatformDbContext db, IServiceProvider services) : AgentTool<NoInput>, IAgentToolDescription
    {
        public static string ToolName => "ledger_probe_v1";

        public static AppAction ToolAction => AppAction.ListBlueprints;

        public static string ToolDescription => "A test tool.";

        public static DateTimeOffset? LeaseSeen { get; private set; }

        public override string Name => ToolName;

        public override AppAction Action => ToolAction;

        protected override Task<ToolDenial?> CheckAsync(NoInput input, CancellationToken cancellationToken) =>
            Task.FromResult(services.GetService<ProbeVisibility>() is { Visible: false } ? new ToolDenial(AgentErrors.ToolNotFound, AgentErrors.NotVisibleOutcome) : null);

        protected override async Task<object> RunAsync(NoInput input, CancellationToken cancellationToken)
        {
            LeaseSeen = await db.Set<AgentTurn>().AsNoTracking().Select(t => t.LeaseExpiresAtUtc).SingleAsync(cancellationToken);
            return new { startedRows = await db.Set<AuditEntry>().CountAsync(a => a.Action == AgentAuditEntries.ToolCallStartedAction, cancellationToken) };
        }
    }

    // Ends the turn while it runs, as a finish arriving from another request would.
    private sealed class ClosingTool(PlatformDbContext db) : AgentTool<NoInput>, IAgentToolDescription
    {
        public static string ToolName => "turn_closer_v1";

        public static AppAction ToolAction => AppAction.ListBlueprints;

        public static string ToolDescription => "A test tool.";

        public override string Name => ToolName;

        public override AppAction Action => ToolAction;

        protected override async Task<object> RunAsync(NoInput input, CancellationToken cancellationToken)
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE [AgentTurns] SET [Status] = N'Completed', [Version] = [Version] + 1", cancellationToken);
            return new { closed = true };
        }
    }

    private sealed class HangingTool : AgentTool<NoInput>, IAgentToolDescription
    {
        public static string ToolName => "hanging_probe_v1";

        public static AppAction ToolAction => AppAction.ListBlueprints;

        public static string ToolDescription => "A test tool.";

        public override string Name => ToolName;

        public override AppAction Action => ToolAction;

        protected override async Task<object> RunAsync(NoInput input, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new { };
        }
    }
}
