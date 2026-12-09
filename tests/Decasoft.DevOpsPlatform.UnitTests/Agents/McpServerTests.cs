using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Infrastructure.Claude;

namespace Decasoft.DevOpsPlatform.UnitTests.Agents;

/// <summary>The catalog served over MCP to the CLI (docs/23 §8.2), and the recorded stream it reads back.</summary>
[TestClass]
public sealed class McpServerTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ToolsListServesExactlyTheCatalogsToolsWithTheirStrictSchemas()
    {
        var catalog = new AgentToolCatalog(AgentToolServices.Catalog).Definitions;

        var answer = await HandleAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");

        var tools = answer["result"]!["tools"]!.AsArray();
        Assert.AreEqual(string.Join(',', catalog.Select(t => t.Name)), string.Join(',', tools.Select(t => (string?)t!["name"])));
        Assert.IsTrue(JsonNode.DeepEquals(catalog[0].InputSchema, tools[0]!["inputSchema"]));
        Assert.IsTrue(tools.All(t => (bool?)t!["annotations"]!["readOnlyHint"] == true));
    }

    [TestMethod]
    public async Task InitializeAnswersTheClientsProtocolVersionAndOffersToolsOnly()
    {
        var answer = await HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{}}}""");

        Assert.AreEqual("2025-06-18|devopsapp|tools", $"{answer["result"]!["protocolVersion"]}|{answer["result"]!["serverInfo"]!["name"]}|{string.Join(',', answer["result"]!["capabilities"]!.AsObject().Select(p => p.Key))}");
    }

    [TestMethod]
    public async Task ToolsCallGoesToTheSessionAndComesBackAsText()
    {
        var session = new EchoSession();

        var answer = await HandleAsync("""{"jsonrpc":"2.0","id":"c1","method":"tools/call","params":{"name":"projects_list_mine_v1","arguments":{}}}""", session);

        Assert.AreEqual("projects_list_mine_v1|{}", session.Calls.Single());
        Assert.AreEqual("c1|text|result for projects_list_mine_v1|true", $"{answer["id"]}|{answer["result"]!["content"]![0]!["type"]}|{answer["result"]!["content"]![0]!["text"]}|{answer["result"]!["isError"]}");
    }

    [TestMethod]
    public async Task ANotificationGetsNoAnswer() =>
        Assert.IsNull(await new McpServer([]).HandleAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", new EchoSession(), TestContext.CancellationToken));

    [TestMethod]
    [DataRow("""{"jsonrpc":"2.0","id":3,"method":"resources/list"}""", -32601)]
    [DataRow("""not json""", -32700)]
    [DataRow("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{}}""", -32602)]
    public async Task AnythingElseIsAJsonRpcError(string request, int code) =>
        Assert.AreEqual(code, (int?)(await HandleAsync(request))["error"]!["code"]);

    [TestMethod]
    public void ASessionIsFoundOnlyByItsOwnTokenAndClosesWithItsTurn()
    {
        var sessions = new McpSessions();
        var token = McpSessions.NewToken();
        var registration = sessions.Open(token, new EchoSession());

        Assert.IsNotNull(sessions.Find(token));
        Assert.IsNull(sessions.Find(McpSessions.NewToken()));
        Assert.IsNull(sessions.Find(null));
        registration.Dispose();
        Assert.IsNull(sessions.Find(token));
    }

    [TestMethod]
    public void TheStreamReaderRebuildsAThinkingTextAndToolUseMessageAndIgnoresASubagentsEvents()
    {
        var reader = new ClaudeStreamReader();
        string[] lines =
        [
            """{"type":"stream_event","event":{"type":"message_start","message":{"id":"m","model":"claude-opus-5-5","usage":{"input_tokens":5,"output_tokens":1}}},"parent_tool_use_id":null}""",
            """{"type":"stream_event","event":{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}}""",
            """{"type":"stream_event","event":{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"c2ln"}}}""",
            """{"type":"stream_event","event":{"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}}""",
            """{"type":"stream_event","event":{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Checking."}}}""",
            """{"type":"stream_event","event":{"type":"content_block_start","index":0,"content_block":{"type":"text","text":"from a subagent"}},"parent_tool_use_id":"toolu_x"}""",
            """{"type":"stream_event","event":{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_01","name":"mcp__devopsapp__inventory_get_resource_v1","input":{}}}}""",
            """{"type":"stream_event","event":{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"resourceRef\":"}}}""",
            """{"type":"stream_event","event":{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"4812}"}}}""",
            """{"type":"stream_event","event":{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":40}}}""",
            """{"type":"stream_event","event":{"type":"message_stop"}}""",
        ];

        var finished = lines.SelectMany(reader.Read).OfType<MessageFinished>().Single();

        Assert.AreEqual(
            """[{"type":"thinking","thinking":"","signature":"c2ln"},{"type":"text","text":"Checking."},{"type":"tool_use","id":"toolu_01","name":"inventory_get_resource_v1","input":{"resourceRef":4812}}]""",
            finished.Message.Content.GetRawText());
        Assert.AreEqual("""tool_use|{"input_tokens":5,"output_tokens":40}""", $"{finished.Message.StopReason}|{finished.Message.Usage?.GetRawText()}");
        Assert.AreEqual("toolu_01|inventory_get_resource_v1|{\"resourceRef\":4812}", $"{finished.ToolUses[0].Id}|{finished.ToolUses[0].Name}|{finished.ToolUses[0].Input.ToJsonString()}");
    }

    [TestMethod]
    public async Task ACallArrivingBeforeItsMessageIsWholeWaitsForIt()
    {
        var ledger = new ToolUseLedger();

        var waiting = ledger.TakeAsync("projects_list_mine_v1", new JsonObject(), TimeSpan.FromSeconds(5), TimeProvider.System, TestContext.CancellationToken);
        Assert.IsFalse(waiting.IsCompleted);
        ledger.Add([new FinishedToolUse("toolu_01", "projects_list_mine_v1", new JsonObject())]);

        Assert.AreEqual("toolu_01", await waiting);
        Assert.IsNull(await ledger.TakeAsync("projects_list_mine_v1", new JsonObject(), TimeSpan.FromMilliseconds(50), TimeProvider.System, TestContext.CancellationToken), "Each id is taken once.");
    }

    private async Task<JsonNode> HandleAsync(string request, IMcpToolSession? session = null) =>
        JsonNode.Parse((await new McpServer(new AgentToolCatalog(AgentToolServices.Catalog).Definitions).HandleAsync(request, session ?? new EchoSession(), TestContext.CancellationToken))!)!;

    private sealed class EchoSession : IMcpToolSession
    {
        public List<string> Calls { get; } = [];

        public Task<ToolOutcome> CallAsync(string name, JsonNode? arguments, CancellationToken cancellationToken)
        {
            Calls.Add($"{name}|{arguments?.ToJsonString()}");
            return Task.FromResult(new ToolOutcome($"result for {name}", IsError: true));
        }
    }
}
