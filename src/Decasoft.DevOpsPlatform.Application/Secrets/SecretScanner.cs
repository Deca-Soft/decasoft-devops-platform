using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>
/// Leans to a hit wherever a rule has to choose: text withheld by mistake costs a rephrase, a secret let through costs a
/// rotation. The canary search runs over the text and every copy, whatever the length or the time budget.
/// </summary>
public sealed partial class SecretScanner(CanarySet canaries, TimeProvider timeProvider) : ISecretScanner
{
    /// <summary>The assistant message ceiling of docs/23 §6, the largest text the detectors read.</summary>
    public const int MaxTextLength = 256 * 1024;

    /// <summary>Past this the canary search itself stops, and a canary is not ruled out.</summary>
    public const int MaxCanarySearchLength = 4 * 1024 * 1024;

    public static readonly TimeSpan TimeBudget = TimeSpan.FromMilliseconds(250);

    private const int DecodingRounds = 2;

    public SecretScan Scan(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length == 0)
        {
            return SecretScan.Clean;
        }

        var hits = new List<SecretHit>();
        if (text.Length > MaxCanarySearchLength)
        {
            hits.Add(new SecretHit(SecretKind.CanarySearchIncomplete, 0, text.Length));
            hits.Add(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length));
            return new SecretScan(hits);
        }

        var copies = Copies(text);
        SearchCanaries(text, copies, hits);

        if (text.Length > MaxTextLength)
        {
            hits.Add(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length));
        }
        else
        {
            // Wall-clock time also counts a pause the scan did not cause (a GC, a busy machine), so one retry comes before failing closed.
            var found = new List<SecretHit>();
            if (!RunDetectors(copies, found) && !RunDetectors(copies, found = []))
            {
                found.Add(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length));
            }

            hits.AddRange(found);
        }

        return new SecretScan([.. hits.Distinct().Order(HitOrder.Instance)]);
    }

    public JsonSecretScan ScanJson(JsonElement json)
    {
        var hits = new List<JsonSecretHit>();
        hits.AddRange(Scan(json.GetRawText()).Hits.Select(hit => new JsonSecretHit(JsonSecretHit.RawText, false, hit.Kind, hit.Start, hit.Length)));

        var index = 0;
        Walk(json);
        return new JsonSecretScan([.. hits.Distinct()]);

        void Walk(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var siblingName = SiblingName(element);
                    foreach (var property in element.EnumerateObject())
                    {
                        Add(property.Name, inPropertyName: true, keyword: null);
                        var keyword = Keyword.OfName(property.Name)
                            ?? (siblingName is not null && property.NameEquals("value") ? siblingName : null);

                        if (property.Value.ValueKind == JsonValueKind.Object && keyword is not null
                            && property.Value.TryGetProperty("value", out var wrapped) && wrapped.ValueKind == JsonValueKind.String)
                        {
                            WalkWrapped(property.Value, keyword);
                        }
                        else if (property.Value.ValueKind == JsonValueKind.String)
                        {
                            Add(property.Value.GetString()!, inPropertyName: false, keyword);
                        }
                        else
                        {
                            Walk(property.Value);
                        }
                    }

                    break;
                case JsonValueKind.Array:
                    Keyword? flag = null;
                    foreach (var item in element.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String)
                        {
                            var value = item.GetString()!;
                            Add(value, inPropertyName: false, flag);
                            flag = Keyword.OfFlag(value);
                        }
                        else
                        {
                            flag = null;
                            Walk(item);
                        }
                    }

                    break;
                case JsonValueKind.String:
                    Add(element.GetString()!, inPropertyName: false, keyword: null);
                    break;
                default:
                    break;
            }
        }

        // {"adminPassword": {"value": "\u2026"}}: ARM and Bicep parameter files wrap the value one level down.
        void WalkWrapped(JsonElement wrapper, Keyword keyword)
        {
            foreach (var property in wrapper.EnumerateObject())
            {
                Add(property.Name, inPropertyName: true, keyword: null);
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    Add(property.Value.GetString()!, inPropertyName: false, property.NameEquals("value") ? keyword : null);
                }
                else
                {
                    Walk(property.Value);
                }
            }
        }

        void Add(string text, bool inPropertyName, Keyword? keyword)
        {
            hits.AddRange(Scan(text).Hits.Select(hit => new JsonSecretHit(index, inPropertyName, hit.Kind, hit.Start, hit.Length)));
            if (keyword is not null && keyword.Accepts(text))
            {
                hits.Add(new JsonSecretHit(index, inPropertyName, SecretKind.KeywordToken, 0, text.Length));
            }

            index++;
        }
    }

    // {"name": "DB_PASSWORD", "value": "\u2026"}: app settings and Kubernetes env entries name the secret in a sibling field.
    private static Keyword? SiblingName(JsonElement element)
    {
        foreach (var name in (string[])["name", "Name", "key", "Key"])
        {
            if (element.TryGetProperty(name, out var named) && named.ValueKind == JsonValueKind.String
                && Keyword.OfName(named.GetString()!) is { } keyword)
            {
                return keyword;
            }
        }

        return null;
    }

    private void SearchCanaries(string text, List<Copy> copies, List<SecretHit> hits)
    {
        foreach (var copy in copies.Prepend(new Copy(text, (start, length) => (start, length), DetectorSet.None)))
        {
            if (copy.Text.Length > MaxCanarySearchLength)
            {
                hits.Add(new SecretHit(SecretKind.CanarySearchIncomplete, 0, text.Length));
                continue;
            }

            canaries.Search(copy.Text, (start, length) => hits.Add(copy.Hit(SecretKind.Canary, start, length)));

            var projection = new StringBuilder(copy.Text.Length);
            var origins = new List<int>(copy.Text.Length);
            for (var index = 0; index < copy.Text.Length; index++)
            {
                if (CanarySet.IsSkeletonCharacter(copy.Text[index]))
                {
                    projection.Append(char.ToLowerInvariant(copy.Text[index]));
                    origins.Add(index);
                }
            }

            canaries.SearchSkeleton(projection.ToString(), (start, length) =>
                hits.Add(copy.Hit(SecretKind.Canary, origins[start], origins[start + length - 1] - origins[start] + 1)));
        }
    }

    /// <summary>The readings of the text the detectors and the canary search read, each knowing how to place a hit in the text.</summary>
    private static List<Copy> Copies(string text)
    {
        var whole = (int _, int _) => (0, text.Length);
        var readable = ReadableText.From(text);
        var copies = new List<Copy> { new(readable.Text, readable.Original, DetectorSet.All) };

        if (text.Any(character => character < 0x20 ? character is not ('\t' or '\n' or '\r') : character is >= '\u007F' and <= '\u009F'))
        {
            var stripped = ReadableText.From(text, parseEscapes: false);
            copies.Add(new Copy(stripped.Text, stripped.Original, DetectorSet.All));
        }

        foreach (var decoded in Decodings(text))
        {
            copies.Add(new Copy(ReadableText.From(decoded).Text, whole, DetectorSet.All));
        }

        var joined = Joined().Replace(readable.Text, string.Empty);
        if (!string.Equals(joined, readable.Text, StringComparison.Ordinal))
        {
            copies.Add(new Copy(joined, whole, DetectorSet.TokenShapes));
        }

        foreach (Match run in Base64Run().Matches(readable.Text))
        {
            if (Base64Text(run.Value) is { } decoded)
            {
                copies.Add(new Copy(decoded, (_, _) => readable.Original(run.Index, run.Length), DetectorSet.TokenShapes));
            }
        }

        foreach (Match basic in BasicCredential().Matches(readable.Text))
        {
            var value = basic.Groups["value"];
            if (Base64Text(value.Value) is { } decoded)
            {
                copies.Add(new Copy(decoded, (_, _) => readable.Original(value.Index, value.Length), DetectorSet.All, BasicCredential: true));
            }
        }

        return copies;
    }

    /// <summary>URL and HTML decoding repeated until nothing changes, at most twice, and string escapes decoded.</summary>
    private static HashSet<string> Decodings(string text)
    {
        var decodings = new HashSet<string>(StringComparer.Ordinal);
        if (text.Contains('%', StringComparison.Ordinal) || text.Contains('&', StringComparison.Ordinal))
        {
            var current = new List<string> { text };
            for (var round = 0; round < DecodingRounds && current.Count > 0; round++)
            {
                var next = new List<string>();
                foreach (var source in current)
                {
                    foreach (var decoded in (string[])[UrlDecoded(source), WebUtility.HtmlDecode(source), WebUtility.HtmlDecode(UrlDecoded(source))])
                    {
                        if (!string.Equals(decoded, source, StringComparison.Ordinal) && decodings.Add(decoded))
                        {
                            next.Add(decoded);
                        }
                    }
                }

                current = next;
            }
        }

        if (text.Contains('\\', StringComparison.Ordinal))
        {
            foreach (var source in decodings.Append(text).ToList())
            {
                var unescaped = StringEscape().Replace(source, Unescape);
                if (!string.Equals(unescaped, source, StringComparison.Ordinal))
                {
                    decodings.Add(unescaped);
                }
            }
        }

        decodings.Remove(text);
        return decodings;
    }

    private static string Unescape(Match escape)
    {
        var body = escape.Value[1..];
        return body[0] switch
        {
            'u' => ((char)Convert.ToInt32(body[1..], 16)).ToString(),
            'x' => ((char)Convert.ToInt32(body[1..], 16)).ToString(),
            'n' => "\n",
            't' => "\t",
            'r' => "\r",
            _ => body,
        };
    }

    private static string UrlDecoded(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return text;
        }
    }

    /// <returns>The text a base64 run carries, or null when it decodes to no readable text.</returns>
    private static string? Base64Text(string run)
    {
        var standard = run.TrimEnd('=').Replace('-', '+').Replace('_', '/');
        standard = standard.PadRight(standard.Length + ((4 - (standard.Length % 4)) % 4), '=');
        var bytes = new byte[standard.Length];
        if (!Convert.TryFromBase64String(standard, bytes, out var written))
        {
            return null;
        }

        string decoded;
        try
        {
            decoded = new UTF8Encoding(false, true).GetString(bytes, 0, written);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        return decoded.Length > 0 && decoded.Count(character => character is >= ' ' and <= '~' or '\t' or '\n' or '\r') >= decoded.Length * 0.9 ? decoded : null;
    }

    private bool RunDetectors(List<Copy> copies, List<SecretHit> hits)
    {
        var started = timeProvider.GetTimestamp();
        try
        {
            foreach (var copy in copies)
            {
                var copyText = new CopyText(copy.Text);
                if (copy.BasicCredential && copy.Text.IndexOf(':', StringComparison.Ordinal) is var colon and >= 0
                    && Keyword.Password.Accepts(copy.Text[(colon + 1)..]))
                {
                    hits.Add(copy.Hit(SecretKind.BasicCredential, 0, copy.Text.Length));
                }

                foreach (var detector in Detectors)
                {
                    if (copy.Detectors == DetectorSet.None || (copy.Detectors == DetectorSet.TokenShapes && !detector.TokenShape) || !detector.MayMatch(copy.Text))
                    {
                        continue;
                    }

                    if (OutOfTime(started))
                    {
                        return false;
                    }

                    foreach (var match in detector.Matches(copy.Text))
                    {
                        if (OutOfTime(started))
                        {
                            return false;
                        }

                        if (detector.Judge(match, copyText) is var (start, length))
                        {
                            hits.Add(copy.Hit(detector.Kind, start, length));
                        }
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }

        return true;
    }

    private bool OutOfTime(long started) => timeProvider.GetElapsedTime(started) > TimeBudget;

    private enum DetectorSet
    {
        None,
        TokenShapes,
        All,
    }

    private sealed record Copy(string Text, Func<int, int, (int Start, int Length)> ToOriginal, DetectorSet Detectors, bool BasicCredential = false)
    {
        public SecretHit Hit(SecretKind kind, int start, int length)
        {
            var (originalStart, originalLength) = ToOriginal(start, length);
            return new SecretHit(kind, originalStart, originalLength);
        }
    }

    private sealed class HitOrder : IComparer<SecretHit>
    {
        public static readonly HitOrder Instance = new();

        public int Compare(SecretHit x, SecretHit y) =>
            x.Start != y.Start ? x.Start.CompareTo(y.Start) : x.Length != y.Length ? y.Length.CompareTo(x.Length) : x.Kind.CompareTo(y.Kind);
    }
}
