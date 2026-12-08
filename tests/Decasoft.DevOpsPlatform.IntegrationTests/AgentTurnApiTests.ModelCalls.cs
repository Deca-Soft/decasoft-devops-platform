using System.Net;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// reserve and complete (docs/23 §4.1, §6.2 step 3, §9, §10), scripted as the Agents host would call them.
public sealed partial class AgentTurnApiTests
{
    private const string Canary = "dopcanary-7Q2Z9X4K8M3W5R1T";
    private const string SlowScanMarker = "this text takes the scan out of time";

    [TestMethod]
    [DataRow("user")]
    [DataRow("system")]
    public async Task CompleteWithARoleOtherThanAssistantIsRefusedAndAudited(string role)
    {
        await using var run = await StartTurnAsync();

        using var refused = await run.CompleteAsync(1, Assistant(Text("Hello.")) with { Role = role });

        Assert.AreEqual($"{HttpStatusCode.BadRequest}|{AgentErrors.AppendRefused}", await CodeAsync(refused));
        Assert.AreEqual($"{AgentAuditEntries.AppendRefusedAction}|role", Assert.ContainsSingle(await LedgerAsync(AgentAuditEntries.AppendRefusedAction)));
        Assert.AreEqual("1|User|True", string.Join(',', await StoredMessagesAsync()));
    }

    [TestMethod]
    public async Task CompleteWithAnUnknownBlockTypeIsRefused()
    {
        await using var run = await StartTurnAsync();

        using var refused = await run.CompleteAsync(1, Assistant(new { type = "image", source = "x" }));

        Assert.AreEqual($"{HttpStatusCode.BadRequest}|{AgentErrors.AppendRefused}", await CodeAsync(refused));
        Assert.AreEqual($"{AgentAuditEntries.AppendRefusedAction}|block_type", Assert.ContainsSingle(await LedgerAsync(AgentAuditEntries.AppendRefusedAction)));
    }

    [TestMethod]
    public async Task CompleteOverTheAssistantMessageSizeIsRefused()
    {
        await using var run = await StartTurnAsync();

        using var refused = await run.CompleteAsync(1, Assistant(Text(new string('a', (256 * 1024) + 1))));

        Assert.AreEqual($"{HttpStatusCode.BadRequest}|{AgentErrors.AppendRefused}", await CodeAsync(refused));
        Assert.AreEqual($"{AgentAuditEntries.AppendRefusedAction}|size", Assert.ContainsSingle(await LedgerAsync(AgentAuditEntries.AppendRefusedAction)));
    }

    [TestMethod]
    public async Task CompleteWithAToolUseIdOutsideTheApisCharactersIsRefused()
    {
        await using var run = await StartTurnAsync();

        using var refused = await run.CompleteAsync(1, Assistant(ToolUse("toolu.01", "projects_list_mine_v1", new { })));

        Assert.AreEqual($"{HttpStatusCode.BadRequest}|{AgentErrors.AppendRefused}", await CodeAsync(refused));
        Assert.AreEqual($"{AgentAuditEntries.AppendRefusedAction}|tool_use", Assert.ContainsSingle(await LedgerAsync(AgentAuditEntries.AppendRefusedAction)));
    }

    [TestMethod]
    public async Task ACanaryInTheTextIsWithheldEndsTheTurnAndClosesTheConversation()
    {
        await using var run = await StartTurnAsync(services => services.AddSingleton(CanarySet.FromValues([Canary])));

        using var completed = await run.CompleteAsync(1, Assistant(Text($"The value is {Canary}.")));

        var answer = await JsonAsync(completed);
        Assert.AreEqual($"{HttpStatusCode.OK}|True|{AgentErrors.OutputWithheld}", $"{completed.StatusCode}|{answer.GetProperty("withheld")}|{answer.GetProperty("code")}");
        Assert.AreEqual($"1|User|True,2|Assistant|False", string.Join(',', await StoredMessagesAsync()));
        Assert.DoesNotContain(Canary, await ContentOfAsync(2), StringComparison.Ordinal);
        Assert.AreEqual($"{AgentTurnStatus.Failed}|{AgentErrors.OutputWithheld}", await TurnEndAsync(run.TurnId));
        Assert.AreEqual($"{ConversationStatus.Closed}|{Conversation.SecretInOutputCloseReason}", await ConversationEndAsync());
    }

    [TestMethod]
    public async Task ASecretInAToolUseInputWithholdsTheMessageTheSameWay()
    {
        await using var run = await StartTurnAsync();

        using var completed = await run.CompleteAsync(1, Assistant(ToolUse("toolu_01", "projects_list_mine_v1", new { note = "Server=db;Database=app;User Id=sa;Password=Xq7#mP2!vL9z" })));

        Assert.AreEqual($"{HttpStatusCode.OK}|True|{AgentErrors.OutputWithheld}", await WithheldAsync(completed));
        Assert.AreEqual("1|User|True,2|Assistant|False", string.Join(',', await StoredMessagesAsync()));
        Assert.DoesNotContain("Xq7#mP2!vL9z", await ContentOfAsync(2), StringComparison.Ordinal);
        Assert.AreEqual($"{AgentTurnStatus.Failed}|{AgentErrors.OutputWithheld}", await TurnEndAsync(run.TurnId));
        Assert.AreEqual($"{ConversationStatus.Open}|", await ConversationEndAsync(), "Only a canary closes the conversation.");
    }

    [TestMethod]
    public async Task AModelOutputScanOutOfTimeWithholdsWithTheOutOfTimeCode()
    {
        await using var run = await StartTurnAsync(services => services.AddScoped<ISecretScanner, OutOfTimeOnMarker>());

        using var completed = await run.CompleteAsync(1, Assistant(Text(SlowScanMarker)));

        Assert.AreEqual($"{HttpStatusCode.OK}|True|{AgentErrors.OutputScanOutOfTime}", await WithheldAsync(completed));
        Assert.AreEqual($"{AgentTurnStatus.Failed}|{AgentErrors.OutputScanOutOfTime}", await TurnEndAsync(run.TurnId));
    }

    [TestMethod]
    public async Task CompleteRepeatedWithTheSameSequenceAndAttemptReturnsTheFirstAnswerAndStoresOneMessage()
    {
        await using var run = await StartTurnAsync();

        using var first = await run.CompleteAsync(1, Assistant(Text("Here are your projects.")));
        using var again = await run.CompleteAsync(1, Assistant(Text("Here are your projects.")));

        Assert.AreEqual(await BodyAsync(first), await BodyAsync(again));
        Assert.AreEqual("1|User|True,2|Assistant|True", string.Join(',', await StoredMessagesAsync()));
    }

    [TestMethod]
    public async Task ReserveRenewsTheLease()
    {
        await using var run = await StartTurnAsync(reserve: false);
        _time.Advance(TimeSpan.FromSeconds(100));

        using var reserved = await run.ReserveAsync(1);

        Assert.AreEqual(HttpStatusCode.OK, reserved.StatusCode);
        Assert.AreEqual(_time.GetUtcNow().AddSeconds(210), await LeaseExpiryAsync(run.TurnId));
    }

    [TestMethod]
    public async Task ReserveWithAnExpiredLeaseIsRefused()
    {
        await using var run = await StartTurnAsync(reserve: false);
        _time.Advance(TimeSpan.FromSeconds(211));

        using var refused = await run.ReserveAsync(1);

        Assert.AreEqual($"{HttpStatusCode.Conflict}|{AgentErrors.LeaseExpired}", await CodeAsync(refused));
    }

    [TestMethod]
    public async Task ReservePastTheTurnsDeadlineIsRefusedAsTimedOut()
    {
        await using var run = await StartTurnAsync(reserve: false);
        _time.Advance(TimeSpan.FromSeconds(200));
        using var renewed = await run.PostAsync("heartbeat");
        _time.Advance(TimeSpan.FromSeconds(101));

        using var refused = await run.ReserveAsync(1);

        Assert.AreEqual($"{HttpStatusCode.BadRequest}|{AgentErrors.TurnTimedOut}", await CodeAsync(refused));
    }

    [TestMethod]
    public async Task ReserveRepeatedWithTheSameSequenceCountsOneModelCall()
    {
        await using var run = await StartTurnAsync(reserve: false);

        using var first = await run.ReserveAsync(1);
        using var again = await run.ReserveAsync(1);

        Assert.AreEqual($"{HttpStatusCode.OK}|{HttpStatusCode.OK}", $"{first.StatusCode}|{again.StatusCode}");
        Assert.AreEqual(1, await ModelCallCountAsync(run.TurnId));
    }

    [TestMethod]
    public async Task TheNinthModelCallOfAMessageIsRefusedAsOverTheLimit()
    {
        await using var run = await StartTurnAsync(reserve: false);
        for (var sequence = 1; sequence <= 8; sequence++)
        {
            using var reserved = await run.ReserveAsync(sequence);
            Assert.AreEqual(HttpStatusCode.OK, reserved.StatusCode);
        }

        using var refused = await run.ReserveAsync(9);

        Assert.AreEqual($"{HttpStatusCode.BadRequest}|{AgentErrors.LimitRefused}", await CodeAsync(refused));
        Assert.AreEqual(8, await ModelCallCountAsync(run.TurnId));
        Assert.AreEqual($"{AgentAuditEntries.LimitRefusedAction}|{AgentErrors.ModelCallsLimit}", Assert.ContainsSingle(await LedgerAsync(AgentAuditEntries.LimitRefusedAction)));
    }

    [TestMethod]
    public async Task ReserveReturnsTheInContextMessagesStoredAfterTheCallersLastSequence()
    {
        await using var run = await StartTurnAsync();
        using var completed = await run.CompleteAsync(1, Assistant(Text("First answer.")));

        using var reserved = await run.ReserveAsync(2, afterSequence: 1);

        var answer = await JsonAsync(reserved);
        Assert.AreEqual("8000||2|Assistant|ModelResponse", $"{answer.GetProperty("maxTokens")}|{answer.GetProperty("systemNoticeCode")}|{Message(answer)}");
    }

    [TestMethod]
    public async Task NoLogLineWrittenDuringCompleteHoldsTheMessageTextOrACanary()
    {
        var log = new LogRecorder();
        await using var run = await StartTurnAsync(services =>
        {
            services.AddSingleton(CanarySet.FromValues([Canary]));
            services.AddSingleton<ILoggerProvider>(log);
        });
        const string Spoken = "The quarterly report lists eleven storage accounts";

        using var clean = await run.CompleteAsync(1, Assistant(Text(Spoken)));
        using var reserved = await run.ReserveAsync(2);
        using var withheld = await run.CompleteAsync(2, Assistant(Text($"{Spoken} and {Canary}.")));

        Assert.AreEqual($"{HttpStatusCode.OK}|{HttpStatusCode.OK}", $"{clean.StatusCode}|{withheld.StatusCode}");
        var written = string.Join('\n', log.Lines.Select(line => $"{line.Message}|{string.Join(';', line.Values)}|{line.Exception}|{string.Join(';', line.Scopes)}"));
        Assert.DoesNotContain(Spoken, written, StringComparison.Ordinal);
        Assert.DoesNotContain(Canary, written, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(AgentErrors.OutputWithheld, written, StringComparison.Ordinal);
    }

    private async Task<TurnRun> StartTurnAsync(Action<IServiceCollection>? services = null, bool reserve = true, UserRoles? queuedAs = null)
    {
        var factory = Host(services);
        var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var agents = AgentsClient(factory);
        var sent = queuedAs is { } roles
            ? new Application.Conversations.MessageSent(Guid.Empty, await QueueWithoutSendAsync(factory, (await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken)).UserId, roles))
            : await SendAsync(circuit, "List my projects.");
        var ticket = (await JsonAsync(await ClaimAsync(agents, Guid.NewGuid()))).GetProperty("ticket").GetString()!;
        var run = new TurnRun(this, factory, circuit, agents, sent.TurnId, ticket);
        if (reserve)
        {
            using var reserved = await run.ReserveAsync(1);
            Assert.AreEqual(HttpStatusCode.OK, reserved.StatusCode);
        }

        return run;
    }

    private static AssistantBody Assistant(params object[] blocks) =>
        new("assistant", blocks, new { input_tokens = 100, output_tokens = 20 }, "end_turn", "claude-opus-5-5");

    private static object Text(string text) => new { type = "text", text };

    private static object ToolUse(string id, string name, object input) => new { type = "tool_use", id, name, input };

    private async Task<string> CodeAsync(HttpResponseMessage response) => $"{response.StatusCode}|{(await JsonAsync(response)).GetProperty("code")}";

    private async Task<string> WithheldAsync(HttpResponseMessage response)
    {
        var answer = await JsonAsync(response);
        return $"{response.StatusCode}|{answer.GetProperty("withheld")}|{answer.GetProperty("code")}";
    }

    private async Task<string> BodyAsync(HttpResponseMessage response) => await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

    private Task<List<string>> LedgerAsync(string action) =>
        InDatabaseAsync(async db => (await db.Set<AuditEntry>().Where(a => a.Action == action).OrderBy(a => a.Id).Select(a => new { a.Action, a.OutcomeCode }).ToListAsync(TestContext.CancellationToken))
            .ConvertAll(a => $"{a.Action}|{a.OutcomeCode}"));

    private Task<List<string>> StoredMessagesAsync() =>
        InDatabaseAsync(async db => (await db.Set<ConversationMessage>().OrderBy(m => m.Sequence).Select(m => new { m.Sequence, m.Role, m.InContext }).ToListAsync(TestContext.CancellationToken))
            .ConvertAll(m => $"{m.Sequence}|{m.Role}|{m.InContext}"));

    private Task<string> ContentOfAsync(int sequence) =>
        InDatabaseAsync(db => db.Set<ConversationMessage>().Where(m => m.Sequence == sequence).Select(m => m.ContentJson).SingleAsync(TestContext.CancellationToken));

    private Task<string> TurnEndAsync(int turnId) =>
        InDatabaseAsync(async db => (await db.Set<AgentTurn>().Where(t => t.Id == turnId).Select(t => new { t.Status, t.ErrorCode }).SingleAsync(TestContext.CancellationToken)) is var t
            ? $"{t.Status}|{t.ErrorCode}"
            : "");

    private Task<string> ConversationEndAsync() =>
        InDatabaseAsync(async db => (await db.Set<Conversation>().Select(c => new { c.Status, c.CloseReason }).SingleAsync(TestContext.CancellationToken)) is var c
            ? $"{c.Status}|{c.CloseReason}"
            : "");

    private Task<DateTimeOffset?> LeaseExpiryAsync(int turnId) =>
        InDatabaseAsync(db => db.Set<AgentTurn>().Where(t => t.Id == turnId).Select(t => t.LeaseExpiresAtUtc).SingleAsync(TestContext.CancellationToken));

    private Task<int> ModelCallCountAsync(int turnId) =>
        InDatabaseAsync(db => db.Set<AgentTurn>().Where(t => t.Id == turnId).Select(t => t.ModelCalls).SingleAsync(TestContext.CancellationToken));

    private sealed record AssistantBody(string Role, object[] Content, object Usage, string StopReason, string ServedModel);

    private sealed class TurnRun(AgentTurnApiTests test, WebHostFactory factory, TestCircuit circuit, HttpClient agents, int turnId, string ticket) : IAsyncDisposable
    {
        public int TurnId => turnId;

        public Task<HttpResponseMessage> ReserveAsync(int sequence, int attempt = 1, int afterSequence = 0) =>
            test.PostAsync(agents, $"/internal/v1/agent/turns/{turnId}/model-calls/{sequence}/{attempt}/reserve", ticket, new { afterSequence });

        public Task<HttpResponseMessage> CompleteAsync(int sequence, AssistantBody body, int attempt = 1) =>
            test.PostAsync(agents, $"/internal/v1/agent/turns/{turnId}/model-calls/{sequence}/{attempt}/complete", ticket, body);

        public Task<HttpResponseMessage> ToolCallAsync(string toolUseId) =>
            test.PostAsync(agents, $"/internal/v1/agent/turns/{turnId}/tool-calls/{toolUseId}", ticket);

        public Task<HttpResponseMessage> PostAsync(string action, object? body = null) =>
            test.PostAsync(agents, $"/internal/v1/agent/turns/{turnId}/{action}", ticket, body);

        public async ValueTask DisposeAsync()
        {
            agents.Dispose();
            await circuit.DisposeAsync();
            await factory.DisposeAsync();
        }
    }

    // Out of time on one marked text only, so every other scan of the run still finishes.
    private sealed class OutOfTimeOnMarker : ISecretScanner
    {
        public SecretScan Scan(string text) =>
            text.Contains(SlowScanMarker, StringComparison.Ordinal) ? new SecretScan([new SecretHit(SecretKind.ScanIncomplete, 0, text.Length)]) { Incomplete = ScanLimit.OutOfTime } : SecretScan.Clean;

        public JsonSecretScan ScanJson(JsonElement json) => new([]);
    }
}
