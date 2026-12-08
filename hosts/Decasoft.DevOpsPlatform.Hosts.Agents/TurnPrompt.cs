using System.Text;
using System.Text.Json;

namespace Decasoft.DevOpsPlatform.Hosts.Agents;

/// <summary>Where a claimed turn starts: what the model reads, and the model call it makes first.</summary>
/// <param name="FirstSequence">After the model calls this turn already completed, so a resumed turn neither repeats nor skips one (DOP-208 item 15).</param>
internal sealed record TurnStart(string Prompt, int FirstSequence, int LastSequence);

/// <summary>
/// The CLI keeps no session between turns (docs/23 §8.2), so each turn gives the model the conversation so far as text:
/// the person's and the assistant's words, oldest first, then the message the turn answers. Tool results are not repeated:
/// the model calls the tools again for data it needs, and the inventory may have changed since.
/// </summary>
internal static class TurnPrompt
{
    public static TurnStart Build(IReadOnlyList<ContextMessage> messages, bool olderMessages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var lastTyped = -1;
        for (var index = messages.Count - 1; index >= 0; index--)
        {
            if (messages[index].Origin == "UserTyped")
            {
                lastTyped = index;
                break;
            }
        }

        var prompt = new StringBuilder();
        var earlier = messages.Take(Math.Max(lastTyped, 0)).Select(Line).Where(line => line is not null).ToList();
        if (earlier.Count > 0 || olderMessages)
        {
            prompt.AppendLine("The conversation so far, oldest first. Tool results are not repeated: call the tools again for any data you need.");
            if (olderMessages)
            {
                prompt.AppendLine("[Older messages are left out.]");
            }

            foreach (var line in earlier)
            {
                prompt.AppendLine(line);
            }

            prompt.AppendLine();
        }

        var answering = lastTyped < 0 ? string.Empty : Texts(messages[lastTyped].ContentJson);
        prompt.AppendLine("The person's new message:");
        prompt.Append(answering);

        var thisTurn = lastTyped < 0 ? [] : messages.Skip(lastTyped + 1).ToList();
        var completedCalls = thisTurn.Count(m => m.Origin == "ModelResponse");
        var started = thisTurn.Select(Line).Where(line => line is not null).ToList();
        if (started.Count > 0)
        {
            prompt.AppendLine();
            prompt.AppendLine();
            prompt.AppendLine("Your reply to it was interrupted and is resumed now. What you had written:");
            foreach (var line in started)
            {
                prompt.AppendLine(line);
            }
        }

        return new TurnStart(prompt.ToString(), completedCalls + 1, messages.Count == 0 ? 0 : messages[^1].Sequence);
    }

    private static string? Line(ContextMessage message) => message.Origin switch
    {
        "UserTyped" => $"Person: {Texts(message.ContentJson)}",
        "ModelResponse" => Assistant(message.ContentJson),
        _ => null,
    };

    private static string? Assistant(string contentJson)
    {
        var text = Texts(contentJson);
        var tools = Blocks(contentJson, "tool_use").Select(block => block.TryGetProperty("name", out var name) ? name.GetString() : null).Where(name => name is not null).ToList();
        var line = new StringBuilder();
        if (text.Length > 0)
        {
            line.Append("Assistant: ").Append(text);
        }

        if (tools.Count > 0)
        {
            line.Append(line.Length > 0 ? " " : "Assistant: ").Append("(used ").AppendJoin(", ", tools).Append(')');
        }

        return line.Length == 0 ? null : line.ToString();
    }

    private static string Texts(string contentJson) =>
        string.Join("\n", Blocks(contentJson, "text").Select(block => block.TryGetProperty("text", out var text) ? text.GetString() : null).Where(text => !string.IsNullOrEmpty(text)));

    private static List<JsonElement> Blocks(string contentJson, string type)
    {
        try
        {
            using var document = JsonDocument.Parse(contentJson);
            return document.RootElement.ValueKind != JsonValueKind.Array
                ? []
                : [.. document.RootElement.EnumerateArray()
                    .Where(block => block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var kind) && kind.GetString() == type)
                    .Select(block => block.Clone())];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
