using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.UnitTests.Reviews;

// Rows shaped as the chat stores them: content arrays of text, tool_use and tool_result blocks.
internal sealed class TranscriptBuilder
{
    private readonly List<TranscriptRow> _rows = [];

    public int LastSequence => _rows.Count;

    public IReadOnlyList<TranscriptRow> Rows => _rows;

    public TranscriptBuilder User(string text) => Add(MessageOrigin.UserTyped, new object[] { new { type = "text", text } });

    public TranscriptBuilder Notice(string text) => Add(MessageOrigin.Notice, new object[] { new { type = "text", text } });

    public TranscriptBuilder Assistant(string text) => Add(MessageOrigin.ModelResponse, new object[] { new { type = "text", text } });

    public TranscriptBuilder ToolUse(string id, string name, object input, string? text = null)
    {
        var blocks = new List<object>();
        if (text is not null)
        {
            blocks.Add(new { type = "text", text });
        }

        blocks.Add(new { type = "tool_use", id, name, input });
        return Add(MessageOrigin.ModelResponse, blocks);
    }

    public TranscriptBuilder ToolResult(string toolUseId, object result) =>
        Add(MessageOrigin.ToolResults, new object[] { new { type = "tool_result", tool_use_id = toolUseId, content = JsonSerializer.Serialize(result, JsonSerializerOptions.Web), is_error = false } });

    public SubmitCheckTranscript Read() => SubmitCheckTranscript.Read(_rows);

    private TranscriptBuilder Add(MessageOrigin origin, object content)
    {
        _rows.Add(new TranscriptRow(_rows.Count + 1, origin, JsonSerializer.Serialize(content)));
        return this;
    }
}
