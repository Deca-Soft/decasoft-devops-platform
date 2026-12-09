using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Web.UI.Conversations;

public enum ChatLineKind
{
    Person,
    Assistant,

    /// <summary>A line the platform writes from a tool's name, never from model text (docs/23 §13).</summary>
    Status,

    /// <summary>The platform's own fixed text, such as a reply withheld for a secret.</summary>
    Notice,
}

public sealed record ChatLine(int Sequence, ChatLineKind Kind, string Text);

/// <summary>What the chat shows of a conversation's stored messages: text only, never thinking or tool results.</summary>
public static class ChatTranscript
{
    private static readonly Dictionary<string, string> ToolLines = new(StringComparer.Ordinal)
    {
        ["projects_list_mine_v1"] = "Read your projects",
        ["blueprints_list_v1"] = "Read the blueprints",
        ["inventory_list_resources_v1"] = "Listed resources in the inventory",
        ["inventory_get_resource_v1"] = "Read a resource in the inventory",
        ["inventory_resolve_names_v1"] = "Looked up names in the inventory",
        ["inventory_compare_environments_v1"] = "Compared two environments",
    };

    public static IEnumerable<ChatLine> Lines(ConversationMessageDto message)
    {
        ArgumentNullException.ThrowIfNull(message);
        switch (message.Origin)
        {
            case MessageOrigin.UserTyped when Texts(message.ContentJson) is { Length: > 0 } typed:
                yield return new ChatLine(message.Sequence, ChatLineKind.Person, typed);
                break;
            case MessageOrigin.Notice when Texts(message.ContentJson) is { Length: > 0 } notice:
                yield return new ChatLine(message.Sequence, ChatLineKind.Notice, notice);
                break;
            case MessageOrigin.ModelResponse when !message.InContext:
                yield return new ChatLine(message.Sequence, ChatLineKind.Notice, Texts(message.ContentJson));
                break;
            case MessageOrigin.ModelResponse:
                if (Texts(message.ContentJson) is { Length: > 0 } reply)
                {
                    yield return new ChatLine(message.Sequence, ChatLineKind.Assistant, reply);
                }

                foreach (var tool in Blocks(message.ContentJson, "tool_use").Select(block => block.TryGetProperty("name", out var name) ? name.GetString() : null))
                {
                    yield return new ChatLine(message.Sequence, ChatLineKind.Status, tool is not null && ToolLines.TryGetValue(tool, out var line) ? line : "Used a tool");
                }

                break;
        }
    }

    private static string Texts(string contentJson) =>
        string.Join("\n\n", Blocks(contentJson, "text").Select(block => block.TryGetProperty("text", out var text) ? text.GetString() : null).Where(text => !string.IsNullOrWhiteSpace(text)));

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
