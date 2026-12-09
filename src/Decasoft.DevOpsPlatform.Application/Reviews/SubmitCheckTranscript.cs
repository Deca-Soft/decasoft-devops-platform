using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

internal enum TranscriptSource
{
    Requester = 1,
    Assistant = 2,
    ToolResult = 3,
}

/// <param name="Texts">Normalized: every text the row holds.</param>
/// <param name="AzureTexts">Normalized: the strings of a tool result's untrusted fields and resource names (docs/23 §4.4 <c>matches_azure_text</c>).</param>
/// <param name="ToolInputs">Normalized: the strings of an assistant row's tool inputs, which <paramref name="Texts"/> holds too.</param>
internal sealed record TranscriptEntry(
    int Sequence, TranscriptSource Source, IReadOnlyList<string> Texts, IReadOnlyList<string> AzureTexts, IReadOnlyList<string> ToolInputs, string? ToolUseId, string? ToolName);

/// <summary>
/// A conversation's rows read for the submit check, in sequence order: the requester's typed messages, the assistant's text,
/// thinking and tool inputs, and each tool result. Notices are platform text about panel clicks, so they count as nobody's words.
/// </summary>
public sealed class SubmitCheckTranscript
{
    private const string UntrustedProperty = "untrusted";

    // Resource and resource group names per tool, as the results name them; the parent, when set, is the array that must hold them.
    private static readonly Dictionary<string, (string[] Names, string? Parent)> AzureNames = new(StringComparer.Ordinal)
    {
        ["inventory_list_resources_v1"] = (["name", "resourceGroup"], null),
        ["inventory_get_resource_v1"] = (["name", "resourceGroup"], null),
        ["inventory_resolve_names_v1"] = (["name"], "candidates"),
        ["inventory_compare_environments_v1"] = (["name", "sourceName", "targetName", "logicalName"], null),
        ["drafts_get_v1"] = (["name"], "targets"),
    };

    private SubmitCheckTranscript(IReadOnlyList<TranscriptEntry> entries) => Entries = entries;

    internal IReadOnlyList<TranscriptEntry> Entries { get; }

    public static SubmitCheckTranscript Read(IEnumerable<TranscriptRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var entries = new List<TranscriptEntry>();
        var toolNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows.OrderBy(r => r.Sequence))
        {
            using var content = JsonDocument.Parse(row.ContentJson);
            switch (row.Origin)
            {
                case MessageOrigin.UserTyped:
                    entries.Add(new TranscriptEntry(row.Sequence, TranscriptSource.Requester, BlockTexts(content.RootElement, "text"), [], [], null, null));
                    break;
                case MessageOrigin.ModelResponse:
                    var toolInputs = ToolInputs(content.RootElement, toolNames);
                    entries.Add(new TranscriptEntry(row.Sequence, TranscriptSource.Assistant, [.. BlockTexts(content.RootElement, "text"), .. BlockTexts(content.RootElement, "thinking"), .. toolInputs], [], toolInputs, null, null));
                    break;
                case MessageOrigin.ToolResults:
                    entries.AddRange(ToolResults(row.Sequence, content.RootElement, toolNames));
                    break;
                default:
                    break;
            }
        }

        return new SubmitCheckTranscript(entries);
    }

    private static List<string> BlockTexts(JsonElement content, string kind)
    {
        var texts = new List<string>();
        if (content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var type) && type.ValueEquals(kind)
                    && block.TryGetProperty(kind, out var text) && text.ValueKind == JsonValueKind.String)
                {
                    texts.Add(SubmitCheckText.Normalize(text.GetString()!));
                }
            }
        }

        return texts;
    }

    private static List<string> ToolInputs(JsonElement content, Dictionary<string, string> toolNames)
    {
        var texts = new List<string>();
        if (content.ValueKind != JsonValueKind.Array)
        {
            return texts;
        }

        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var type) && type.ValueEquals("tool_use"))
            {
                if (block.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && block.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                {
                    toolNames[id.GetString()!] = name.GetString()!;
                }

                if (block.TryGetProperty("input", out var input))
                {
                    Walk(input, texts, azure: null, names: null, parent: null, untrusted: false);
                }
            }
        }

        return texts;
    }

    private static IEnumerable<TranscriptEntry> ToolResults(int sequence, JsonElement content, Dictionary<string, string> toolNames)
    {
        if (content.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object || !block.TryGetProperty("type", out var type) || !type.ValueEquals("tool_result"))
            {
                continue;
            }

            var toolUseId = block.TryGetProperty("tool_use_id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
            var toolName = toolUseId is not null && toolNames.TryGetValue(toolUseId, out var known) ? known : null;
            var names = toolName is not null && AzureNames.TryGetValue(toolName, out var named) ? named : default((string[] Names, string? Parent)?);
            var texts = new List<string>();
            var azure = new List<string>();
            foreach (var payload in Payloads(block))
            {
                try
                {
                    using var parsed = JsonDocument.Parse(payload);
                    Walk(parsed.RootElement, texts, azure, names, parent: null, untrusted: false);
                }
                catch (JsonException)
                {
                    texts.Add(SubmitCheckText.Normalize(payload));
                }
            }

            yield return new TranscriptEntry(sequence, TranscriptSource.ToolResult, texts, azure, [], toolUseId, toolName);
        }
    }

    private static IEnumerable<string> Payloads(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content))
        {
            yield break;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            yield return content.GetString()!;
        }
        else if (content.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in content.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    yield return text.GetString()!;
                }
            }
        }
    }

    private static void Walk(JsonElement node, List<string> texts, List<string>? azure, (string[] Names, string? Parent)? names, string? parent, bool untrusted, string? property = null, bool insideParent = false)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var child in node.EnumerateObject())
                {
                    var childUntrusted = untrusted || string.Equals(child.Name, UntrustedProperty, StringComparison.Ordinal);
                    if (untrusted)
                    {
                        var key = SubmitCheckText.Normalize(child.Name);
                        texts.Add(key);
                        azure?.Add(key);
                    }

                    Walk(child.Value, texts, azure, names, child.Name, childUntrusted, child.Name, insideParent || (names?.Parent is { } p && string.Equals(parent, p, StringComparison.Ordinal)));
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in node.EnumerateArray())
                {
                    Walk(item, texts, azure, names, parent, untrusted, property, insideParent);
                }

                break;
            case JsonValueKind.String:
                var value = SubmitCheckText.Normalize(node.GetString()!);
                texts.Add(value);
                if (azure is not null && (untrusted || IsAzureName(names, property, insideParent)))
                {
                    azure.Add(value);
                }

                break;
            case JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False:
                texts.Add(node.GetRawText());
                break;
            default:
                break;
        }
    }

    private static bool IsAzureName((string[] Names, string? Parent)? names, string? property, bool insideParent) =>
        names is { } n && property is not null && n.Names.Contains(property, StringComparer.Ordinal) && (n.Parent is null || insideParent);
}
