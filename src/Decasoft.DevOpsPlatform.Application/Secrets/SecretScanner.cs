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
    private const int UnescapeRounds = 3;
    private const int UnpackDepth = 2;
    private const int MinimumBase64RunLength = 40;
    private const int MinimumBase64FieldLength = 16;
    private const int LongestFieldName = 64;
    private const int LongestDecodedRun = 400;
    private const int MostBasicCredentials = 16;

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
                    string? command = null;
                    foreach (var item in element.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String)
                        {
                            var value = item.GetString()!;
                            Add(value, inPropertyName: false, flag);
                            flag = Keyword.OfFlag(value) ?? (command is null ? null : ArgumentFlag(command, value));
                            command ??= CommandName(value);
                        }
                        else
                        {
                            flag = null;
                            command ??= string.Empty;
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
            if (keyword is not null && (keyword.Accepts(text) || keyword.AcceptsWord(text)))
            {
                hits.Add(new JsonSecretHit(index, inPropertyName, SecretKind.KeywordToken, 0, text.Length));
            }

            index++;
        }
    }

    // {"name": "DB_PASSWORD", "value": "\u2026"}: app settings and Kubernetes env entries name the secret in a sibling field;
    // a secret read back from Key Vault carries its id.
    private static Keyword? SiblingName(JsonElement element)
    {
        if (element.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && KeyVaultSecretUrl().IsMatch(id.GetString()!))
        {
            return Keyword.AnyValue;
        }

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

        var decoded = Decodings(text);
        if (decoded.Count > 0)
        {
            copies.Add(new Copy(decoded.Text, decoded.ToOriginal, DetectorSet.All));
        }

        if (HtmlTag().IsMatch(readable.Text))
        {
            copies.Add(new Copy(WithoutTags(readable.Text), readable.Original, DetectorSet.All));
        }

        var joined = Joined().Replace(readable.Text, string.Empty);
        if (!string.Equals(joined, readable.Text, StringComparison.Ordinal))
        {
            copies.Add(new Copy(joined, whole, DetectorSet.TokenShapes));
        }

        var unpacked = new Segments();
        Unpack(readable.Text, readable.Original, unpacked, depth: 0);
        if (unpacked.Count > 0)
        {
            copies.Add(new Copy(unpacked.Text, unpacked.ToOriginal, DetectorSet.All));
        }

        foreach (var basic in BasicCredential().Matches(readable.Text).Take(MostBasicCredentials))
        {
            var value = basic.Groups["value"];
            if (Base64Text(value.Value) is { } credential)
            {
                copies.Add(new Copy(credential, (_, _) => readable.Original(value.Index, value.Length), DetectorSet.All, BasicCredential: true));
            }
        }

        return copies;
    }

    /// <summary>
    /// Each line holding an escape, URL- and HTML-decoded up to twice and string-unescaped, each reading placed on its own
    /// line: a decoded copy costs about what its lines cost, not a whole copy of the text per way of decoding.
    /// </summary>
    private static Segments Decodings(string text)
    {
        var segments = new Segments();
        for (var start = 0; start <= text.Length;)
        {
            var end = text.IndexOf('\n', start);
            end = end < 0 ? text.Length : end;
            var line = text[start..end];
            if (line.AsSpan().IndexOfAny('%', '&', '\\') >= 0)
            {
                foreach (var reading in LineDecodings(line))
                {
                    segments.Add(ReadableText.From(reading).Text, (start, end - start));
                }
            }

            start = end + 1;
        }

        return segments;
    }

    private static HashSet<string> LineDecodings(string line)
    {
        var html = line;
        var full = line;
        for (var round = 0; round < DecodingRounds; round++)
        {
            html = html.Contains('&', StringComparison.Ordinal) ? WebUtility.HtmlDecode(html) : html;
            full = full.AsSpan().IndexOfAny('%', '&', '+') >= 0 ? WebUtility.HtmlDecode(UrlDecoded(full)) : full;
        }

        var readings = new HashSet<string>(StringComparer.Ordinal) { html };
        if (line.Contains('%', StringComparison.Ordinal))
        {
            readings.Add(full);
        }

        if (line.Contains('\\', StringComparison.Ordinal))
        {
            // JSON escaped inside JSON is unescaped once per level, up to three.
            foreach (var source in readings.Append(line).ToList())
            {
                var unescaped = source;
                for (var round = 0; round < UnescapeRounds && unescaped.Contains('\\', StringComparison.Ordinal); round++)
                {
                    var next = StringEscape().Replace(unescaped, Unescape);
                    if (string.Equals(next, unescaped, StringComparison.Ordinal))
                    {
                        break;
                    }

                    unescaped = next;
                    readings.Add(unescaped);
                }
            }
        }

        readings.Remove(line);
        return readings;
    }

    // Base64 runs (the first 400 characters of a longer one), short base64 values under a name, and lists of character codes,
    // decoded; what they decode to is unpacked once more (.dockerconfigjson holds "auth" fields).
    private static void Unpack(string text, Func<int, int, (int Start, int Length)> toOriginal, Segments into, int depth)
    {
        var found = new List<(string Text, (int Start, int Length) Original)>();
        foreach (var (start, length) in Base64Runs(text))
        {
            var name = FieldNameBefore(text, start);
            if ((length < MinimumBase64RunLength && name is null)
                || Base64Text(text.Substring(start, Math.Min(length, LongestDecodedRun))) is not { } decoded)
            {
                continue;
            }

            var colon = decoded.IndexOf(':', StringComparison.Ordinal);
            var reading = name is null ? decoded
                : name.TrimStart('_').Equals("auth", StringComparison.OrdinalIgnoreCase) && colon > 0 ? "password: " + decoded[(colon + 1)..]
                : name + ": " + decoded;
            found.Add((reading, toOriginal(start, length)));
        }

        foreach (Match escapes in EscapeRun().Matches(text))
        {
            found.Add((StringEscape().Replace(escapes.Value, Unescape), toOriginal(escapes.Index, escapes.Length)));
        }

        foreach (Match codes in CharacterCodes().Matches(text))
        {
            if (CharacterCodesText(codes.Value) is { } decoded)
            {
                found.Add((decoded, toOriginal(codes.Index, codes.Length)));
            }
        }

        foreach (var (decoded, original) in found)
        {
            into.Add(decoded, original);
            if (depth + 1 < UnpackDepth)
            {
                Unpack(decoded, (_, _) => original, into, depth + 1);
            }
        }
    }

    /// <summary>
    /// Runs of base64 characters (either alphabet) long enough to decode, with their padding: one pass over the text, as a
    /// pattern tried at every position costs more than the rest of the unpacking.
    /// </summary>
    private static IEnumerable<(int Start, int Length)> Base64Runs(string text)
    {
        for (var at = 0; at < text.Length;)
        {
            if (!IsBase64Character(text[at]))
            {
                at++;
                continue;
            }

            var start = at;
            while (at < text.Length && IsBase64Character(text[at]))
            {
                at++;
            }

            var end = at;
            while (at < text.Length && at - end < 2 && text[at] == '=')
            {
                at++;
            }

            var bounded = at == text.Length || (!IsBase64Character(text[at]) && text[at] != '=');
            if (bounded && at - start >= MinimumBase64FieldLength)
            {
                yield return (start, at - start);
            }
        }
    }

    /// <summary>The name a value sits under ("auth": "\u2026", data: password: \u2026, _auth=\u2026), or null.</summary>
    private static string? FieldNameBefore(string text, int start)
    {
        var at = start - 1;
        at -= at >= 0 && text[at] is '"' or '\'' ? 1 : 0;
        while (at >= 0 && text[at] is ' ' or '\t')
        {
            at--;
        }

        if (at < 0 || text[at] is not (':' or '='))
        {
            return null;
        }

        at--;
        while (at >= 0 && text[at] is ' ' or '\t')
        {
            at--;
        }

        at -= at >= 0 && text[at] is '"' or '\'' ? 1 : 0;
        var end = at + 1;
        while (at >= 0 && end - at <= LongestFieldName && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '.' or '-'))
        {
            at--;
        }

        return end - at > 1 ? text[(at + 1)..end] : null;
    }

    private static bool IsBase64Character(char character) => char.IsAsciiLetterOrDigit(character) || character is '+' or '/' or '_' or '-';

    private static string? CharacterCodesText(string list)
    {
        var characters = new StringBuilder();
        foreach (var code in list.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = code.Trim();
            var value = trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? Convert.ToInt32(trimmed[2..], 16)
                : int.Parse(trimmed, System.Globalization.CultureInfo.InvariantCulture);
            if (value is < 0x20 or > 0x7E)
            {
                return null;
            }

            characters.Append((char)value);
        }

        return characters.ToString();
    }

    // Tags become blanks of the same length, so offsets hold: a row ends a line, a cell starts with a tab (a table), and a
    // definition's description starts with ":" ("<dt>Password</dt><dd>X</dd>").
    private static string WithoutTags(string text) =>
        HtmlTag().Replace(text, tag =>
        {
            var name = tag.Groups["name"].Value.ToLowerInvariant();
            var lead = name switch { "/tr" => '\n', "td" or "th" => '\t', "dd" => ':', _ => ' ' };
            return lead + new string(' ', tag.Length - 1);
        });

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
            >= '0' and <= '7' => ((char)Convert.ToInt32(body, 8)).ToString(),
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
            // PowerShell's -EncodedCommand is UTF-16: every second byte of ASCII text is zero.
            var oddZeros = Enumerable.Range(0, written / 2).Count(pair => bytes[(2 * pair) + 1] == 0);
            decoded = written >= 4 && written % 2 == 0 && oddZeros >= written / 2 * 0.9
                ? Encoding.Unicode.GetString(bytes, 0, written)
                : new UTF8Encoding(false, true).GetString(bytes, 0, written);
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

                    foreach (var found in detector.Find(copyText))
                    {
                        if (OutOfTime(started))
                        {
                            return false;
                        }

                        if (found is var (start, length))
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

    /// <summary>Decoded pieces of the text in one copy, each knowing the stretch of the text it came from.</summary>
    private sealed class Segments
    {
        private readonly StringBuilder _text = new();
        private readonly List<int> _starts = [];
        private readonly List<(int Start, int Length)> _originals = [];

        public int Count => _starts.Count;

        public string Text => _text.ToString();

        public void Add(string text, (int Start, int Length) original)
        {
            if (_text.Length > 0)
            {
                _text.Append("\n\n");
            }

            _starts.Add(_text.Length);
            _originals.Add(original);
            _text.Append(text);
        }

        public (int Start, int Length) ToOriginal(int start, int length)
        {
            var first = _originals[Piece(start)];
            var last = _originals[Piece(start + Math.Max(1, length) - 1)];
            var from = Math.Min(first.Start, last.Start);
            return (from, Math.Max(first.Start + first.Length, last.Start + last.Length) - from);
        }

        private int Piece(int at)
        {
            var piece = _starts.BinarySearch(at);
            return piece >= 0 ? piece : Math.Max(0, ~piece - 1);
        }
    }

    private sealed class HitOrder : IComparer<SecretHit>
    {
        public static readonly HitOrder Instance = new();

        public int Compare(SecretHit x, SecretHit y) =>
            x.Start != y.Start ? x.Start.CompareTo(y.Start) : x.Length != y.Length ? y.Length.CompareTo(x.Length) : x.Kind.CompareTo(y.Kind);
    }
}
