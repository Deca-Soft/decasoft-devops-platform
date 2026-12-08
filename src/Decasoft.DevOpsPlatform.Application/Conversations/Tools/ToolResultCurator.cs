using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Secrets;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Tools;

/// <summary>
/// A result that says itself what a cut left out: the curator keeps its first rows that fit, so a page resumes after the last
/// row kept and a name left out is named, never skipped.
/// </summary>
public interface ICuttableToolResult
{
    int RowCount { get; }

    /// <returns>This result with only its first <paramref name="count"/> rows, marked as cut, saying what the others were.</returns>
    object KeepFirst(int count);
}

/// <summary>
/// A tool's DTO made into the result the model reads (docs/23 §4.1 step 9, §4.3, §9): every string value normalized, stripped of
/// control and format characters and secret-scanned (property names, tag keys among them, pass as they are), and the whole cut
/// to <see cref="AgentLimits.MaxToolResultBytes"/>.
/// </summary>
public sealed class ToolResultCurator(ISecretScanner secrets, AgentLimits limits)
{
    public const string WithheldSecret = "[withheld: looked like a secret]";
    public const string WithheldUnfinished = "[withheld: the secret check could not finish]";

    /// <summary>Set on the result's top level when rows were dropped to fit the limit.</summary>
    public const string TruncatedProperty = "resultTruncated";

    /// <summary>A result's own top-level flag, set too when the limit cut it, so the two never disagree.</summary>
    public const string OwnTruncatedProperty = "truncated";

    /// <returns>The result as compact JSON.</returns>
    public string Curate(object result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var node = Cleaned(result);
        var json = node.ToJsonString(ToolJson.Options);
        if (Fits(json))
        {
            return json;
        }

        return result is ICuttableToolResult cuttable && FirstRowsThatFit(cuttable) is { } cut ? cut : Fit(node);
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

    private JsonNode Cleaned(object result) => Clean(JsonSerializer.SerializeToNode(result, result.GetType(), ToolJson.Options) ?? new JsonObject());

    private bool Fits(string json) => Encoding.UTF8.GetByteCount(json) <= limits.MaxToolResultBytes;

    // The most rows that fit, found by halving; null when the result is over the limit even without rows.
    private string? FirstRowsThatFit(ICuttableToolResult result)
    {
        string? fitting = null;
        var (low, high) = (0, result.RowCount - 1);
        while (low <= high)
        {
            var count = low + ((high - low) / 2);
            var node = Cleaned(result.KeepFirst(count));
            if (node is JsonObject root)
            {
                root[TruncatedProperty] = true;
            }

            var json = node.ToJsonString(ToolJson.Options);
            if (Fits(json))
            {
                fitting = json;
                low = count + 1;
            }
            else
            {
                high = count - 1;
            }
        }

        return fitting;
    }

    // Drops the last row of the largest list until the result fits, so what is left is whole rows and says it was cut.
    private string Fit(JsonNode node)
    {
        var json = node.ToJsonString(ToolJson.Options);
        while (!Fits(json))
        {
            if (Largest(node) is not { } list || node is not JsonObject root)
            {
                return new JsonObject { [TruncatedProperty] = true, ["message"] = "The result was over the size limit and could not be cut to whole rows." }.ToJsonString(ToolJson.Options);
            }

            list.RemoveAt(list.Count - 1);
            root[TruncatedProperty] = true;
            if (root[OwnTruncatedProperty] is JsonValue own && own.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            {
                root[OwnTruncatedProperty] = true;
            }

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
