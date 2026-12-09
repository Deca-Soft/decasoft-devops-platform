using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Infrastructure.Claude;

namespace Decasoft.DevOpsPlatform.UnitTests.Agents;

/// <summary>
/// The fake Claude of the adapter's tests (docs/23 §16, "scripted harness"): it plays a recorded <c>stream-json</c> script
/// and makes the CLI's MCP calls through the host's own session, so the adapter runs exactly as with the real CLI.
/// </summary>
internal sealed class ScriptedClaude(McpSessions sessions, Func<ScriptedRun, Task> script) : IClaudeProcessLauncher
{
    public ScriptedRun? Run { get; private set; }

    public IClaudeProcess Start(ClaudeProcessStart start)
    {
        Run = new ScriptedRun(start, sessions);
        Run.Play(script);
        return Run;
    }
}

internal sealed class ScriptedRun(ClaudeProcessStart start, McpSessions sessions) : IClaudeProcess
{
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _killed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ClaudeProcessStart Start { get; } = start;

    public TextWriter Input { get; } = new StringWriter();

    public TextReader Output => new LineReader(_lines.Reader);

    public TextReader Errors { get; set; } = new StringReader(string.Empty);

    public bool Killed { get; private set; }

    public bool HasExited => _exited.Task.IsCompleted;

    /// <summary>A script that waits here runs until the adapter kills the CLI.</summary>
    public Task UntilKilled => _killed.Task;

    public string? SettingsSeen { get; private set; }

    /// <summary>Whether the adapter waited for the CLI's exit after it killed it, as <c>Process.Kill</c> asks.</summary>
    public bool WaitedAfterKill { get; private set; }

    public bool FolderExistedWhenWaited { get; private set; }

    public void Play(Func<ScriptedRun, Task> script) => _ = Task.Run(async () =>
    {
        SettingsSeen = await File.ReadAllTextAsync(Path.Combine(Start.WorkingDirectory, ClaudeCliSettings.SettingsFile));
        try
        {
            await script(this);
        }
        finally
        {
            _lines.Writer.TryComplete();
            _exited.TrySetResult();
        }
    });

    public void Emit(params string[] lines)
    {
        foreach (var line in lines)
        {
            _lines.Writer.TryWrite(line);
        }
    }

    /// <summary>What the CLI does for a tool call: an MCP <c>tools/call</c> with the bearer token its environment holds.</summary>
    public Task<ToolOutcome> CallToolAsync(string name, string argumentsJson) =>
        (sessions.Find(Start.Environment[ClaudeCliSettings.McpTokenVariable]) ?? throw new InvalidOperationException("No MCP session for the token."))
            .CallAsync(name, JsonNode.Parse(argumentsJson), CancellationToken.None);

    public void Kill()
    {
        Killed = true;
        _killed.TrySetResult();
        _lines.Writer.TryComplete();
        _exited.TrySetResult();
    }

    public Task WaitForExitAsync(CancellationToken cancellationToken)
    {
        if (Killed)
        {
            WaitedAfterKill = true;
            FolderExistedWhenWaited = Directory.Exists(Start.WorkingDirectory);
        }

        return _exited.Task.WaitAsync(cancellationToken);
    }

    public void Dispose()
    {
    }

    private sealed class LineReader(ChannelReader<string> lines) : TextReader
    {
        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            await lines.WaitToReadAsync(cancellationToken) && lines.TryRead(out var line) ? line : null;
    }
}

/// <summary>Recorded <c>stream-json</c> lines, shaped as Claude Code writes them with <c>--include-partial-messages</c>.</summary>
internal static class StreamLines
{
    public static string Init(string outputStyle = "Concise") =>
        Line(new { type = "system", subtype = "init", session_id = "s1", model = "claude-opus-5-5", output_style = outputStyle, mcp_servers = new[] { new { name = "devopsapp", status = "connected" } } });

    public static string[] Text(string id, string text, string stopReason = "end_turn") =>
    [
        Start(id),
        Event(new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } }),
        Event(new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = text[..(text.Length / 2)] } }),
        Event(new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = text[(text.Length / 2)..] } }),
        Event(new { type = "content_block_stop", index = 0 }),
        Line(new { type = "assistant", message = new { id, role = "assistant", content = new[] { new { type = "text", text } } }, parent_tool_use_id = (string?)null }),
        Event(new { type = "message_delta", delta = new { stop_reason = stopReason }, usage = new { output_tokens = 9 } }),
        Event(new { type = "message_stop" }),
    ];

    public static string[] ToolUses(string id, params (string ToolUseId, string Tool, string InputJson)[] uses) =>
    [
        Start(id),
        .. uses.SelectMany((use, index) => new[]
        {
            Event(new { type = "content_block_start", index, content_block = new { type = "tool_use", id = use.ToolUseId, name = ClaudeCliSettings.McpToolPrefix + use.Tool, input = new { } } }),
            Event(new { type = "content_block_delta", index, delta = new { type = "input_json_delta", partial_json = use.InputJson } }),
            Event(new { type = "content_block_stop", index }),
        }),
        Event(new { type = "message_delta", delta = new { stop_reason = "tool_use" }, usage = new { output_tokens = 30 } }),
        Event(new { type = "message_stop" }),
    ];

    /// <summary>An <c>assistant</c> frame with no stream events before it, as the non-streaming fallback writes one.</summary>
    public static string Unstreamed(string id, string text) =>
        Line(new { type = "assistant", message = new { id, role = "assistant", model = "claude-opus-5-5", content = new[] { new { type = "text", text } }, stop_reason = "end_turn" }, parent_tool_use_id = (string?)null });

    /// <summary>The message the CLI writes itself when an API error ends the turn: model <c>&lt;synthetic&gt;</c>, with the error's kind.</summary>
    public static string SyntheticError(string error, string text) =>
        Line(new { type = "assistant", message = new { id = Guid.NewGuid().ToString(), model = "<synthetic>", role = "assistant", content = new[] { new { type = "text", text } } }, error, parent_tool_use_id = (string?)null });

    public static string Result(bool isError = false, string subtype = "success", string result = "") =>
        Line(new { type = "result", subtype, is_error = isError, result, total_cost_usd = 0.01 });

    public static string ApiError(int status) => Line(new { type = "system", subtype = "api_error", error = new { status, message = "Request failed" } });

    /// <summary>The CLI's documented <c>system/api_retry</c> event: <c>error</c> is the category as a string, the status is <c>error_status</c>.</summary>
    public static string ApiRetry(int status, string error) =>
        Line(new { type = "system", subtype = "api_retry", attempt = 1, max_retries = 10, retry_delay_ms = 500, error_status = status, error, uuid = Guid.NewGuid().ToString(), session_id = "s" });

    private static string Start(string id) =>
        Event(new { type = "message_start", message = new { id, type = "message", role = "assistant", model = "claude-opus-5-5", content = Array.Empty<object>(), usage = new { input_tokens = 120, cache_read_input_tokens = 80, output_tokens = 1, service_tier = "standard" } } });

    private static string Event(object streamEvent) => Line(new { type = "stream_event", @event = streamEvent, session_id = "s1", parent_tool_use_id = (string?)null });

    private static string Line(object value) => JsonSerializer.Serialize(value);
}

internal sealed class RecordingSink(Func<string, ToolOutcome>? answer = null) : IModelTurnSink
{
    public List<ModelMessage> Messages { get; } = [];

    public List<string> ToolUseIds { get; } = [];

    public bool Accept { get; set; } = true;

    public Task<bool> OnMessageAsync(ModelMessage message, CancellationToken cancellationToken)
    {
        lock (Messages)
        {
            Messages.Add(message);
        }

        return Task.FromResult(Accept);
    }

    public Task<ToolOutcome> CallToolAsync(string toolUseId, CancellationToken cancellationToken)
    {
        lock (ToolUseIds)
        {
            ToolUseIds.Add(toolUseId);
        }

        return Task.FromResult(answer?.Invoke(toolUseId) ?? new ToolOutcome($$"""{"for":"{{toolUseId}}"}""", IsError: false));
    }
}
