using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;

namespace Decasoft.DevOpsPlatform.Infrastructure.Claude;

/// <summary>One CLI session's side of the catalog: the calls its model makes.</summary>
public interface IMcpToolSession
{
    Task<ToolOutcome> CallAsync(string name, JsonNode? arguments, CancellationToken cancellationToken);
}

/// <summary>The open CLI sessions of this host, each found by the 256-bit bearer token its MCP configuration names (docs/23 §8.2).</summary>
public sealed class McpSessions
{
    private readonly ConcurrentDictionary<string, IMcpToolSession> _sessions = new(StringComparer.Ordinal);

    public int Count => _sessions.Count;

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public IDisposable Open(string token, IMcpToolSession session)
    {
        if (!_sessions.TryAdd(token, session))
        {
            throw new InvalidOperationException("A session token was issued twice.");
        }

        return new Registration(this, token);
    }

    public IMcpToolSession? Find(string? token) => token is not null && _sessions.TryGetValue(token, out var session) ? session : null;

    private sealed class Registration(McpSessions sessions, string token) : IDisposable
    {
        public void Dispose() => sessions._sessions.TryRemove(token, out _);
    }
}

/// <summary>
/// The catalog as an MCP server over streamable HTTP (docs/23 §8.2): JSON-RPC <c>initialize</c>, <c>ping</c>,
/// <c>tools/list</c> and <c>tools/call</c>, one message per POST, answered as <c>application/json</c>. The tools are the
/// catalog's own definitions; what a call may do is decided by the Web host, never here.
/// </summary>
public sealed class McpServer
{
    public const string ProtocolVersion = "2025-06-18";

    /// <summary>The largest request body read; a tool's input is far smaller.</summary>
    public const int MaxRequestBytes = 64 * 1024;

    private readonly JsonArray _tools;

    public McpServer(IEnumerable<ToolDefinition> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        _tools = [.. tools.Select(tool => (JsonNode)new JsonObject
        {
            ["name"] = tool.Name,
            ["description"] = tool.Description,
            ["inputSchema"] = tool.InputSchema.DeepClone(),
            ["annotations"] = new JsonObject { ["readOnlyHint"] = true },
        })];
    }

    /// <returns>The JSON-RPC answer; null for a notification, which gets no body.</returns>
    public async Task<string?> HandleAsync(string body, IMcpToolSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        JsonObject? request;
        try
        {
            request = JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
            return Error(null, -32700, "Parse error");
        }

        if (request is null || request["method"] is not JsonValue methodValue || !methodValue.TryGetValue<string>(out var method))
        {
            return Error(null, -32600, "Invalid request");
        }

        var id = request["id"]?.DeepClone();
        if (id is null)
        {
            return null;
        }

        var parameters = request["params"] as JsonObject;
        return method switch
        {
            "initialize" => Answer(id, new JsonObject
            {
                ["protocolVersion"] = parameters?["protocolVersion"] is JsonValue asked && asked.TryGetValue<string>(out var version) ? version : ProtocolVersion,
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                ["serverInfo"] = new JsonObject { ["name"] = ClaudeCliSettings.McpServerName, ["version"] = "1" },
            }),
            "ping" => Answer(id, new JsonObject()),
            "tools/list" => Answer(id, new JsonObject { ["tools"] = _tools.DeepClone() }),
            "tools/call" => await CallAsync(id, parameters, session, cancellationToken).ConfigureAwait(false),
            _ => Error(id, -32601, "Method not found"),
        };
    }

    private static async Task<string> CallAsync(JsonNode id, JsonObject? parameters, IMcpToolSession session, CancellationToken cancellationToken)
    {
        if (parameters?["name"] is not JsonValue nameValue || !nameValue.TryGetValue<string>(out var name))
        {
            return Error(id, -32602, "Invalid params");
        }

        var outcome = await session.CallAsync(name, parameters["arguments"], cancellationToken).ConfigureAwait(false);
        return Answer(id, new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = outcome.Content }),
            ["isError"] = outcome.IsError,
        });
    }

    private static string Answer(JsonNode id, JsonNode result) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();

    private static string Error(JsonNode? id, int code, string message) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString();
}
