using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;

namespace Decasoft.DevOpsPlatform.Infrastructure.Claude;

internal abstract record StreamEvent;

/// <param name="ToolUses">The message's tool calls, by id, with the catalog's tool name and the input as sent.</param>
internal sealed record MessageFinished(ModelMessage Message, IReadOnlyList<FinishedToolUse> ToolUses) : StreamEvent;

internal sealed record FinishedToolUse(string Id, string Name, JsonNode Input);

/// <param name="Text">The result's text and errors, read only to classify a failure; never logged or stored.</param>
internal sealed record TurnResult(bool IsError, string? Subtype, string Text) : StreamEvent;

internal sealed record ApiErrorSeen(int? Status, string Text) : StreamEvent;

internal sealed record SessionStarted(string? OutputStyle) : StreamEvent;

/// <summary>An <c>assistant</c> frame of a message whose stream events never came: it can't be stored whole, so the turn fails.</summary>
internal sealed record UnstreamedMessage : StreamEvent;

/// <summary>
/// The message the CLI writes itself when an API error ends the turn (model <c>&lt;synthetic&gt;</c>, an <c>error</c> kind such as
/// <c>authentication_failed</c> or <c>rate_limit</c>): it classifies the ending and is never stored.
/// </summary>
internal sealed record CliErrorSeen(string? Kind) : StreamEvent;

/// <summary>
/// Reads the CLI's <c>stream-json</c> output, one line at a time, and rebuilds each API message from its raw stream events
/// (<c>--include-partial-messages</c>): a message is whole at its <c>message_stop</c>, with every block, its stop reason and
/// its usage, the shape <c>complete</c> takes (docs/23 §4.1).
/// </summary>
internal sealed class ClaudeStreamReader
{
    private static readonly HashSet<string> UsageCounts = new(StringComparer.Ordinal)
    {
        "input_tokens", "output_tokens", "cache_creation_input_tokens", "cache_read_input_tokens",
    };

    private readonly SortedDictionary<int, BlockBuilder> _blocks = [];
    private JsonObject _usage = [];
    private string? _model;
    private string? _stopReason;
    private const string SyntheticModel = "<synthetic>";

    private readonly HashSet<string> _streamed = new(StringComparer.Ordinal);
    private bool _inMessage;

    public IEnumerable<StreamEvent> Read(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return [];
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            return [];
        }

        if (root is not JsonObject frame || Text(frame["type"]) is not { } type
            // A subagent's own events; the CLI here runs none, and they are never part of the turn's messages.
            || (frame["parent_tool_use_id"] is JsonValue parent && parent.GetValueKind() == JsonValueKind.String))
        {
            return [];
        }

        return type switch
        {
            "stream_event" when frame["event"] is JsonObject streamEvent => Stream(streamEvent),
            "system" when Text(frame["subtype"]) == "init" => [new SessionStarted(Text(frame["output_style"]))],
            "system" when Text(frame["subtype"]) is "api_error" or "api_retry" => [ApiError(frame)],
            "assistant" when Text(frame["error"]) is { } || Text(frame["message"]?["model"]) == SyntheticModel => [new CliErrorSeen(Text(frame["error"]))],
            "assistant" when Text(frame["message"]?["id"]) is not { } id || !_streamed.Contains(id) => [new UnstreamedMessage()],
            "result" => [Result(frame)],
            _ => [],
        };
    }

    private IEnumerable<StreamEvent> Stream(JsonObject streamEvent)
    {
        switch (Text(streamEvent["type"]))
        {
            case "message_start":
                _blocks.Clear();
                _usage = [];
                _stopReason = null;
                _inMessage = true;
                _model = Text(streamEvent["message"]?["model"]);
                if (Text(streamEvent["message"]?["id"]) is { } started)
                {
                    _streamed.Add(started);
                }

                MergeUsage(streamEvent["message"]?["usage"]);
                break;
            case "content_block_start" when _inMessage && Index(streamEvent) is { } start && streamEvent["content_block"] is JsonObject block:
                _blocks[start] = BlockBuilder.Start(block);
                break;
            case "content_block_delta" when _inMessage && Index(streamEvent) is { } at && _blocks.TryGetValue(at, out var open) && streamEvent["delta"] is JsonObject delta:
                open.Add(delta);
                break;
            case "message_delta" when _inMessage:
                _stopReason = Text(streamEvent["delta"]?["stop_reason"]) ?? _stopReason;
                MergeUsage(streamEvent["usage"]);
                break;
            case "message_stop" when _inMessage:
                _inMessage = false;
                return [Finish()];
        }

        return [];
    }

    private MessageFinished Finish()
    {
        var content = new JsonArray();
        var toolUses = new List<FinishedToolUse>();
        foreach (var block in _blocks.Values)
        {
            if (block.Build() is { } built)
            {
                content.Add(built);
                if (block.ToolUse is { } toolUse)
                {
                    toolUses.Add(toolUse);
                }
            }
        }

        JsonElement? usage = _usage.Count == 0 ? null : JsonSerializer.SerializeToElement(_usage);
        var message = new ModelMessage(JsonSerializer.SerializeToElement(content), usage, _stopReason, _model);
        _blocks.Clear();
        return new MessageFinished(message, toolUses);
    }

    private void MergeUsage(JsonNode? usage)
    {
        if (usage is not JsonObject counts)
        {
            return;
        }

        foreach (var (key, value) in counts)
        {
            if (UsageCounts.Contains(key) && value is JsonValue number && number.TryGetValue<long>(out var count))
            {
                _usage[key] = count;
            }
        }
    }

    private static ApiErrorSeen ApiError(JsonObject frame)
    {
        // The documented api_retry frame carries error as a string category; indexing it would throw.
        var error = frame["error"] as JsonObject;
        var status = Number(error?["status"]) ?? Number(frame["error_status"]);
        return new ApiErrorSeen(status, $"{Text(error?["message"])} {Text(error?["formatted"])}");
    }

    private static TurnResult Result(JsonObject frame)
    {
        var errors = frame["errors"] is JsonArray list ? string.Join(' ', list.Select(e => e?.ToJsonString())) : string.Empty;
        return new TurnResult(frame["is_error"] is JsonValue flag && flag.TryGetValue<bool>(out var isError) && isError, Text(frame["subtype"]), $"{Text(frame["result"])} {errors}");
    }

    private static int? Index(JsonObject streamEvent) => Number(streamEvent["index"]);

    private static int? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private sealed class BlockBuilder
    {
        private readonly string _type;
        private readonly StringBuilder _text = new();
        private readonly StringBuilder _json = new();
        private readonly StringBuilder _signature = new();
        private readonly string? _id;
        private readonly string? _name;
        private readonly string? _data;
        private readonly JsonNode? _startInput;

        private BlockBuilder(JsonObject block)
        {
            _type = Text(block["type"]) ?? string.Empty;
            _id = Text(block["id"]);
            _name = Text(block["name"]) is { } name && name.StartsWith(ClaudeCliSettings.McpToolPrefix, StringComparison.Ordinal)
                ? name[ClaudeCliSettings.McpToolPrefix.Length..]
                : Text(block["name"]);
            _data = Text(block["data"]);
            _startInput = block["input"]?.DeepClone();
            _text.Append(Text(block["text"]) ?? Text(block["thinking"]));
            _signature.Append(Text(block["signature"]));
        }

        public FinishedToolUse? ToolUse { get; private set; }

        public static BlockBuilder Start(JsonObject block) => new(block);

        public void Add(JsonObject delta)
        {
            switch (Text(delta["type"]))
            {
                case "text_delta":
                    _text.Append(Text(delta["text"]));
                    break;
                case "thinking_delta":
                    _text.Append(Text(delta["thinking"]));
                    break;
                case "signature_delta":
                    _signature.Append(Text(delta["signature"]));
                    break;
                case "input_json_delta":
                    _json.Append(Text(delta["partial_json"]));
                    break;
            }
        }

        // Only the block types complete accepts, with only their own fields; any other type is left out.
        public JsonObject? Build()
        {
            switch (_type)
            {
                case "text":
                    return new JsonObject { ["type"] = "text", ["text"] = _text.ToString() };
                case "thinking":
                    return new JsonObject { ["type"] = "thinking", ["thinking"] = _text.ToString(), ["signature"] = _signature.ToString() };
                case "redacted_thinking":
                    return new JsonObject { ["type"] = "redacted_thinking", ["data"] = _data };
                case "tool_use":
                    var input = Input();
                    ToolUse = new FinishedToolUse(_id ?? string.Empty, _name ?? string.Empty, input.DeepClone());
                    return new JsonObject { ["type"] = "tool_use", ["id"] = _id, ["name"] = _name, ["input"] = input };
                default:
                    return null;
            }
        }

        private JsonNode Input()
        {
            if (_json.Length == 0)
            {
                return _startInput?.DeepClone() ?? new JsonObject();
            }

            try
            {
                return JsonNode.Parse(_json.ToString()) ?? new JsonObject();
            }
            catch (JsonException)
            {
                // Not an object: complete refuses the message as a bad tool_use, which ends the turn honestly.
                return JsonValue.Create(_json.ToString())!;
            }
        }
    }
}
