using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Secrets;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Tools;

/// <summary>
/// A tool's DTO made into the result the model reads (docs/23 §4.1 step 9, §4.3, §9): every string normalized, stripped of
/// control and format characters and secret-scanned, and the whole cut to <see cref="AgentLimits.MaxToolResultBytes"/>.
/// </summary>
public sealed class ToolResultCurator(ISecretScanner secrets, AgentLimits limits)
{
    public const string WithheldSecret = "[withheld: looked like a secret]";
    public const string WithheldUnfinished = "[withheld: the secret check could not finish]";

    /// <summary>Set on the result's top level when rows were dropped to fit the limit.</summary>
    public const string TruncatedProperty = "resultTruncated";

    /// <returns>The result as compact JSON.</returns>
    public string Curate(object result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var node = JsonSerializer.SerializeToNode(result, result.GetType(), ToolJson.Options) ?? new JsonObject();
        node = Clean(node);
        return Fit(node);
    }

    /// <summary>NFKC, then without control and format characters (Cc and Cf: zero-width and bidi overrides among them).</summary>
    public static string Normalize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var normalized = value.Normalize(NormalizationForm.FormKC);
        var kept = new StringBuilder(normalized.Length);
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format))
            {
                kept.Append(rune.ToString());
            }
        }

        return kept.ToString();
    }

    private JsonNode Clean(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).ToList())
                {
                    if (obj[name] is { } child && Clean(child) is var cleaned && !ReferenceEquals(cleaned, child))
                    {
                        obj[name] = cleaned;
                    }
                }

                return obj;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is { } item && Clean(item) is var cleaned && !ReferenceEquals(cleaned, item))
                    {
                        array[i] = cleaned;
                    }
                }

                return array;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                return JsonValue.Create(Scanned(Normalize(value.GetValue<string>())));
            default:
                return node;
        }
    }

    private string Scanned(string value)
    {
        var scan = secrets.Scan(value);
        return !scan.Found ? value : scan.Hits.Any(hit => hit.Kind is not (SecretKind.ScanIncomplete or SecretKind.CanarySearchIncomplete)) ? WithheldSecret : WithheldUnfinished;
    }

    // Drops the last row of the largest list until the result fits, so what is left is whole rows and says it was cut.
    private string Fit(JsonNode node)
    {
        var json = node.ToJsonString(ToolJson.Options);
        while (Encoding.UTF8.GetByteCount(json) > limits.MaxToolResultBytes)
        {
            if (Largest(node) is not { } list || node is not JsonObject root)
            {
                return new JsonObject { [TruncatedProperty] = true, ["message"] = "The result was over the size limit and could not be cut to whole rows." }.ToJsonString(ToolJson.Options);
            }

            list.RemoveAt(list.Count - 1);
            root[TruncatedProperty] = true;
            json = node.ToJsonString(ToolJson.Options);
        }

        return json;
    }

    private static JsonArray? Largest(JsonNode? node) => node switch
    {
        JsonArray array => new[] { array.Count > 0 ? array : null }.Concat(array.Select(Largest)).Where(a => a is { Count: > 0 }).MaxBy(a => a!.ToJsonString().Length),
        JsonObject obj => obj.Select(p => Largest(p.Value)).Where(a => a is { Count: > 0 }).MaxBy(a => a!.ToJsonString().Length),
        _ => null,
    };
}
