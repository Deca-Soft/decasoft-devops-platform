using System.Buffers;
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
    private const int MinimumCharacterCodes = 8;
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
            return new SecretScan(hits) { Incomplete = ScanLimit.TextTooLong };
        }

        // The wall clock also counts pauses the scan did not cause (a GC, a busy machine): the retry gets a fresh budget, as one
        // with only what was left would fail closed on every such pause.
        var started = timeProvider.GetTimestamp();
        var clock = new CopyClock(() => OutOfTime(started));
        var copies = Copies(text, clock);
        var retried = clock.Stopped;
        if (retried)
        {
            started = timeProvider.GetTimestamp();
            clock = new CopyClock(() => OutOfTime(started));
            copies = Copies(text, clock);
        }

        ScanLimit? incomplete = null;
        var copyTooLongForCanaries = SearchCanaries(text, copies, hits);
        if (clock.Stopped)
        {
            hits.Add(new SecretHit(SecretKind.CanarySearchIncomplete, 0, text.Length));
            hits.Add(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length));
            incomplete = text.Length > MaxTextLength ? ScanLimit.TextTooLong : ScanLimit.OutOfTime;
        }
        else if (text.Length > MaxTextLength)
        {
            hits.Add(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length));
            incomplete = ScanLimit.TextTooLong;
        }
        else
        {
            var found = new List<SecretHit>();
            if (!RunDetectors(copies, found, started) && (retried || !RunDetectors(copies, found = [], timeProvider.GetTimestamp())))
            {
                found.Add(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length));
                incomplete = ScanLimit.OutOfTime;
            }

            hits.AddRange(found);
        }

        // NFKC can make a copy longer than the text, and past the canary search's limit: trying again would stop the same way,
        // whatever the clock did.
        if (copyTooLongForCanaries)
        {
            incomplete = ScanLimit.TextTooLong;
        }

        return new SecretScan([.. hits.Distinct().Order(HitOrder.Instance)]) { Incomplete = incomplete };
    }

    public JsonSecretScan ScanJson(JsonElement json)
    {
        var hits = new List<JsonSecretHit>();
        var raw = Scan(json.GetRawText());
        var incomplete = raw.Incomplete;
        hits.AddRange(raw.Hits.Select(hit => new JsonSecretHit(JsonSecretHit.RawText, false, hit.Kind, hit.Start, hit.Length)));

        var index = 0;
        Walk(json, inherited: null, direct: false);
        return new JsonSecretScan([.. hits.Distinct()]) { Incomplete = incomplete };

        // A string with no name of its own ("value", "default", an array item) takes the keyword of the nearest parent that
        // names a secret: {"passwords": ["X"]}, {"credentials": {"prod": {"value": "X"}}}, {"functionKeys": {"default": "X"}}.
        void Walk(JsonElement element, Keyword? inherited, bool direct)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var siblingName = SiblingName(element);
                    foreach (var property in element.EnumerateObject())
                    {
                        Add(property.Name, inPropertyName: true, keyword: null);
                        var unnamed = IsUnnamedValue(property.Name);
                        var own = Keyword.OfName(property.Name) ?? (siblingName is not null && unnamed ? siblingName : null);
                        var keyword = own ?? (!unnamed ? null : direct ? inherited : inherited?.Nested);
                        var passedDown = EndsWithKeyword(property.Name) ? keyword : null;

                        if (property.Value.ValueKind == JsonValueKind.Object && keyword is not null
                            && property.Value.TryGetProperty("value", out var wrapped) && wrapped.ValueKind == JsonValueKind.String)
                        {
                            WalkWrapped(property.Value, keyword, fromParent: own is null && !direct);
                        }
                        else if (property.Value.ValueKind == JsonValueKind.String)
                        {
                            Add(property.Value.GetString()!, inPropertyName: false, keyword, fromParent: own is null && !direct);
                        }
                        else
                        {
                            Walk(property.Value, passedDown ?? inherited, direct: passedDown is not null);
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
                            Add(value, inPropertyName: false, flag ?? inherited?.Nested, fromParent: flag is null && !direct);
                            flag = Keyword.OfFlag(value) ?? (command is null ? null : ArgumentFlag(command, value));
                            command ??= CommandName(value);
                        }
                        else
                        {
                            flag = null;
                            command ??= string.Empty;
                            Walk(item, inherited, direct);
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
        void WalkWrapped(JsonElement wrapper, Keyword keyword, bool fromParent)
        {
            foreach (var property in wrapper.EnumerateObject())
            {
                Add(property.Name, inPropertyName: true, keyword: null);
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    Add(property.Value.GetString()!, inPropertyName: false, property.NameEquals("value") ? keyword : null, fromParent);
                }
                else
                {
                    Walk(property.Value, keyword, direct: false);
                }
            }
        }

        // A single word counts after a password name or right under it ({"passwords": ["sunshine"]}), never past another name.
        void Add(string text, bool inPropertyName, Keyword? keyword, bool fromParent = false)
        {
            var scan = Scan(text);
            hits.AddRange(scan.Hits.Select(hit => new JsonSecretHit(index, inPropertyName, hit.Kind, hit.Start, hit.Length)));
            incomplete = incomplete == ScanLimit.TextTooLong ? incomplete : scan.Incomplete ?? incomplete;
            if (keyword is not null && (keyword.Accepts(text) || (!fromParent && keyword.AcceptsWord(text))))
            {
                hits.Add(new JsonSecretHit(index, inPropertyName, SecretKind.KeywordToken, 0, text.Length));
            }

            index++;
        }
    }

    // "passwords", "credentials", "functionKeys" name what they hold; "tokenSettings" and "passwordPolicy" name settings.
    private static bool EndsWithKeyword(string name) =>
        HasKeywordStem(name) && KeywordInName().Matches(name).LastOrDefault() is { } keyword && name.Length - (keyword.Index + keyword.Length) <= 1
        && (keyword.Index + keyword.Length == name.Length || char.ToLowerInvariant(name[^1]) == 's');

    private static bool IsUnnamedValue(string name) =>
        name is "value" or "Value" or "defaultValue" or "DefaultValue" or "default" or "Default" or "data" or "Data";

    // {"name": "DB_PASSWORD", "value": "\u2026"}: app settings and Kubernetes env entries name the secret in a sibling field;
    // a secret read back from Key Vault carries its id; {"type": "securestring"} and {"type": "password"} say it outright.
    private static Keyword? SiblingName(JsonElement element)
    {
        if (element.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && KeyVaultSecretUrl().IsMatch(id.GetString()!))
        {
            return Keyword.AnyValue;
        }

        if (element.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
            && type.GetString() is { } typeName
            && (typeName.Equals("password", StringComparison.OrdinalIgnoreCase) || typeName.Equals("securestring", StringComparison.OrdinalIgnoreCase)))
        {
            return Keyword.Password;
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

    /// <returns>True when a copy was longer than <see cref="MaxCanarySearchLength"/> and went unsearched.</returns>
    private bool SearchCanaries(string text, List<Copy> copies, List<SecretHit> hits)
    {
        if (!canaries.HasCanaries)
        {
            return false;
        }

        var copyTooLong = false;

        // A readable copy that is the text itself (nothing to make readable) is the same search, so it is not run twice; nor is a
        // skeleton equal to one already searched (joining lines drops no letter or digit).
        var skeletons = new List<(string Skeleton, List<(int Start, int Length)> Found)>();
        foreach (var copy in copies.Where(copy => !ReferenceEquals(copy.Text, text)).Prepend(new Copy(text, (start, length) => (start, length), DetectorSet.None)))
        {
            if (copy.Text.Length > MaxCanarySearchLength)
            {
                hits.Add(new SecretHit(SecretKind.CanarySearchIncomplete, 0, text.Length));
                copyTooLong = true;
                continue;
            }

            canaries.Search(copy.Text, (start, length) => hits.Add(copy.Hit(SecretKind.Canary, start, length)));

            var projection = ArrayPool<char>.Shared.Rent(copy.Text.Length);
            var origins = ArrayPool<int>.Shared.Rent(copy.Text.Length);
            try
            {
                var count = 0;
                for (var index = 0; index < copy.Text.Length; index++)
                {
                    var character = copy.Text[index];
                    if (CanarySet.IsSkeletonCharacter(character))
                    {
                        // Letters and digits of ASCII only: setting the 0x20 bit is their lower case.
                        projection[count] = (char)(character | 0x20);
                        origins[count++] = index;
                    }
                }

                var skeleton = projection.AsSpan(0, count);
                List<(int Start, int Length)>? searched = null;
                foreach (var earlier in skeletons)
                {
                    if (skeleton.SequenceEqual(earlier.Skeleton))
                    {
                        searched = earlier.Found;
                        break;
                    }
                }
                if (searched is null)
                {
                    searched = [];
                    canaries.SearchSkeleton(skeleton, (start, length) => searched.Add((start, length)));
                    skeletons.Add((skeleton.ToString(), searched));
                }

                foreach (var (start, length) in searched)
                {
                    hits.Add(copy.Hit(SecretKind.Canary, origins[start], origins[start + length - 1] - origins[start] + 1));
                }
            }
            finally
            {
                ArrayPool<char>.Shared.Return(projection);
                ArrayPool<int>.Shared.Return(origins);
            }
        }

        return copyTooLong;
    }

    /// <summary>The readings of the text the detectors and the canary search read, each knowing how to place a hit in the text.</summary>
    private static List<Copy> Copies(string text, CopyClock clock)
    {
        var copies = new List<Copy>();
        try
        {
            AddCopies(text, clock, copies);
        }
        catch (RegexMatchTimeoutException)
        {
            clock.Stop();
        }

        return copies;
    }

    private static void AddCopies(string text, CopyClock clock, List<Copy> copies)
    {
        var whole = (int _, int _) => (0, text.Length);
        var readable = ReadableText.From(text);
        copies.Add(new Copy(readable.Text, readable.Original, DetectorSet.All, Readable: readable));

        var stripped = text.AsSpan().IndexOfAny(ControlCharacters) >= 0 ? ReadableText.From(text, parseEscapes: false) : null;
        if (stripped is not null)
        {
            copies.Add(new Copy(stripped.Text, stripped.Original, DetectorSet.All, Readable: stripped));
        }

        var decoded = Decodings(text, clock);
        if (decoded.Count > 0)
        {
            AddNew(copies, new Copy(decoded.Text, decoded.ToOriginal, DetectorSet.All));
        }

        if (HtmlBlocks(readable.Text, clock) is { } html)
        {
            AddNew(copies, new Copy(html.Text, (start, length) => OriginalOf(readable, html, start, length), DetectorSet.All));
        }

        if (KeywordSpellings(readable.Text, clock) is { } spelled)
        {
            AddNew(copies, new Copy(spelled.Text, (start, length) => OriginalOf(readable, spelled, start, length), DetectorSet.All));
        }

        if (clock.Stopped)
        {
            return;
        }

        var joined = Joined().Replace(readable.Text, string.Empty);
        if (!string.Equals(joined, readable.Text, StringComparison.Ordinal))
        {
            copies.Add(new Copy(joined, whole, DetectorSet.TokenShapes));
        }

        var unpacked = new Segments();
        Unpack(readable.Text, readable.Original, unpacked, depth: 0, clock);
        if (stripped is not null && !string.Equals(stripped.Text, readable.Text, StringComparison.Ordinal))
        {
            Unpack(stripped.Text, stripped.Original, unpacked, depth: 0, clock);
        }

        if (unpacked.Count > 0)
        {
            copies.Add(new Copy(unpacked.Text, unpacked.ToOriginal, DetectorSet.All));
        }

        foreach (var basic in BasicCredential().Matches(readable.Text).Take(MostBasicCredentials))
        {
            var value = basic.Groups["value"];
            if (clock.Spend(Work(value.Length)))
            {
                return;
            }

            if (Base64Text(value.Value) is { } credential)
            {
                copies.Add(new Copy(credential, (_, _) => readable.Original(value.Index, value.Length), DetectorSet.All, BasicCredential: true));
            }
        }
    }

    private static int Work(int characters) => 1 + (characters / CharactersPerWork);

    /// <summary>
    /// Each line holding an escape, URL- and HTML-decoded up to twice and string-unescaped, each reading placed on its own
    /// line: a decoded copy costs about what its lines cost, not a whole copy of the text per way of decoding.
    /// </summary>
    private static Segments Decodings(string text, CopyClock clock)
    {
        var segments = new Segments();
        for (var start = 0; start <= text.Length;)
        {
            var end = text.IndexOf('\n', start);
            end = end < 0 ? text.Length : end;
            if (text.AsSpan(start, end - start).IndexOfAny('%', '&', '\\') >= 0)
            {
                if (clock.Spend(Work(end - start)))
                {
                    break;
                }

                var line = text[start..end];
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

    // Base64 runs (the first 400 of a longer one), short base64 values under a name and lists of character codes, decoded and
    // read as the text is (readable, control-stripped); what they decode to is unpacked once more (.dockerconfigjson's "auth").
    private static void Unpack(string text, Func<int, int, (int Start, int Length)> toOriginal, Segments into, int depth, CopyClock clock)
    {
        var found = new List<(string Text, (int Start, int Length) Original)>();
        foreach (var (start, length) in Base64Runs(text))
        {
            if (clock.Spend())
            {
                return;
            }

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
            if (clock.Spend(Work(escapes.Length)))
            {
                return;
            }

            found.Add((StringEscape().Replace(escapes.Value, Unescape), toOriginal(escapes.Index, escapes.Length)));
        }

        foreach (var codes in CharacterCodeLists(text))
        {
            if (clock.Spend(Work(codes.Length)))
            {
                return;
            }

            if (CharacterCodesText(codes.Value) is { } decoded)
            {
                found.Add((decoded, toOriginal(codes.Index, codes.Length)));
            }
        }

        foreach (var (decoded, original) in found)
        {
            if (clock.Spend(Work(decoded.Length)))
            {
                return;
            }

            var readable = ReadableText.From(decoded).Text;
            var stripped = decoded.AsSpan().IndexOfAny(ControlCharacters) >= 0 ? ReadableText.From(decoded, parseEscapes: false).Text : null;
            into.Add(readable, original);
            if (stripped is not null)
            {
                into.Add(stripped, original);
            }

            if (depth + 1 < UnpackDepth)
            {
                Unpack(readable, (_, _) => original, into, depth + 1, clock);
                if (stripped is not null && !string.Equals(stripped, readable, StringComparison.Ordinal))
                {
                    Unpack(stripped, (_, _) => original, into, depth + 1, clock);
                }
            }
        }
    }

    /// <summary>
    /// Runs of base64 characters (either alphabet) long enough to decode, with their padding: one pass over the text, as a
    /// pattern tried at every position costs more than the rest of the unpacking. A run that counts has 14 characters or more
    /// before its padding, so only every 14th character is looked at until one is in a run.
    /// </summary>
    private static IEnumerable<(int Start, int Length)> Base64Runs(string text)
    {
        const int shortest = MinimumBase64FieldLength - 2;
        for (var probe = shortest - 1; probe < text.Length;)
        {
            if (!IsBase64Character(text[probe]))
            {
                probe += shortest;
                continue;
            }

            var start = probe;
            while (start > 0 && IsBase64Character(text[start - 1]))
            {
                start--;
            }

            var end = probe + 1;
            while (end < text.Length && IsBase64Character(text[end]))
            {
                end++;
            }

            var at = end;
            while (at < text.Length && at - end < 2 && text[at] == '=')
            {
                at++;
            }

            var bounded = at == text.Length || (!IsBase64Character(text[at]) && text[at] != '=');
            if (bounded && at - start >= MinimumBase64FieldLength)
            {
                yield return (start, at - start);
            }

            probe = (at == end ? end + 1 : at) + shortest - 1;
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

    private static bool IsBase64Character(char character) => Base64Characters.Contains(character);

    // A list of character codes holds eight or more numbers: the pattern is tried only at the first digit of such a stretch
    // (numbers in hex letters and digits, between blanks and commas), since trying it at every digit costs more than the rest
    // of the unpacking.
    private static IEnumerable<Match> CharacterCodeLists(string text)
    {
        var next = 0;
        for (var at = text.AsSpan().IndexOfAnyInRange('0', '9'); at >= 0;)
        {
            if (at >= next && (at == 0 || !(char.IsLetterOrDigit(text[at - 1]) || text[at - 1] is '_' or '.')) && NumbersFrom(text, at) >= MinimumCharacterCodes)
            {
                var codes = CharacterCodesAt().Match(text, at);
                if (codes.Success)
                {
                    yield return codes;
                    next = codes.Index + codes.Length;
                }
            }

            var skip = at + 1 < text.Length ? text.AsSpan(at + 1).IndexOfAnyInRange('0', '9') : -1;
            at = skip < 0 ? -1 : at + 1 + skip;
        }
    }

    private static int NumbersFrom(string text, int at)
    {
        var numbers = 0;
        while (at < text.Length && numbers < MinimumCharacterCodes)
        {
            var start = at;
            while (at < text.Length && (char.IsAsciiHexDigit(text[at]) || text[at] is 'x' or 'X'))
            {
                at++;
            }

            if (at == start)
            {
                break;
            }

            numbers++;
            start = at;
            while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == ','))
            {
                at++;
            }

            if (at == start)
            {
                break;
            }
        }

        return numbers;
    }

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

    private static (int Start, int Length) OriginalOf(ReadableText readable, MappedText mapped, int start, int length)
    {
        var (mappedStart, mappedLength) = mapped.ToOriginal(start, length);
        return readable.Original(mappedStart, mappedLength);
    }

    private static void AddNew(List<Copy> copies, Copy copy)
    {
        if (!copies.Exists(earlier => string.Equals(earlier.Text, copy.Text, StringComparison.Ordinal)))
        {
            copies.Add(copy);
        }
    }

    /// <summary>
    /// Each run of lines holding HTML tags, laid out as text: a row per line, a tab before each cell, ":" before a
    /// definition's description, the blanks between tags dropped. Only those lines are copied, so one tag in a long text
    /// costs one line.
    /// </summary>
    private static MappedText? HtmlBlocks(string text, CopyClock clock)
    {
        if (!text.Contains('<', StringComparison.Ordinal))
        {
            return null;
        }

        // A blank line does not end a block: a table often has one between its header row and its data.
        MappedText? blocks = null;
        var blockStart = -1;
        var blockEnd = -1;
        for (var start = 0; start <= text.Length;)
        {
            var end = text.IndexOf('\n', start);
            end = end < 0 ? text.Length : end;
            var line = text.AsSpan(start, end - start);
            var tagged = line.Contains('<') && HtmlTag().Match(text, start, end - start).Success;
            if (tagged)
            {
                if (clock.Spend())
                {
                    return blocks;
                }

                blockStart = blockStart < 0 ? start : blockStart;
                blockEnd = end;
            }
            else if (blockStart >= 0 && !line.IsWhiteSpace())
            {
                LayOutHtml(text, blockStart, blockEnd, blocks ??= new MappedText(), clock);
                blockStart = -1;
            }

            start = end + 1;
        }

        if (blockStart >= 0)
        {
            LayOutHtml(text, blockStart, blockEnd, blocks ??= new MappedText(), clock);
        }

        return blocks;
    }

    private static void LayOutHtml(string text, int start, int end, MappedText into, CopyClock clock)
    {
        var at = start;
        foreach (Match tag in HtmlTag().Matches(text, start))
        {
            if (tag.Index >= end)
            {
                break;
            }

            if (clock.Spend(Work(tag.Index - at)))
            {
                return;
            }

            AppendContent(text, at, tag.Index, into);
            var lead = tag.Groups["name"].Value.ToLowerInvariant() switch
            {
                "td" or "th" => '\t',
                "dd" => ':',
                "/tr" or "/dd" or "dt" or "br" or "/p" or "/div" or "/li" or "table" or "/table" or "dl" or "/dl" => '\n',
                "tr" or "/td" or "/th" or "/dt" => '\0',
                _ => ' ',
            };
            if (lead != '\0')
            {
                into.Append(lead, tag.Index, tag.Index + tag.Length);
            }

            at = tag.Index + tag.Length;
        }

        AppendContent(text, at, end, into);
        into.Append('\n', Math.Max(start, end - 1), end);
    }

    private static void AppendContent(string text, int start, int end, MappedText into)
    {
        while (start < end && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        for (var at = start; at < end; at++)
        {
            into.Append(text[at] is '\r' or '\n' ? ' ' : text[at], at, at + 1);
        }
    }

    /// <summary>
    /// The lines where a keyword is written another way, rewritten with the keyword, each with the lines after it: look-alike
    /// symbols ("p@$$w0rd"), spaced letters, a one-letter typo or a short form before a separator ("pasword:", "pword:"),
    /// Spanish "contra" where it means the password, leader dots ("Password.......... X"), and a code fence between a label
    /// and its value.
    /// </summary>
    private static MappedText? KeywordSpellings(string text, CopyClock clock)
    {
        var edits = new List<(int Start, int End, string Replacement)>();
        var prosAndCons = new ProsAndConsLines();
        foreach (Match spelling in KeywordSpelling().Matches(text))
        {
            if (clock.Spend())
            {
                return null;
            }

            var end = spelling.Index + spelling.Length;
            var spaced = spelling.Groups["spaced"].Success;
            var word = spaced ? spelling.Value.Replace(" ", string.Empty, StringComparison.Ordinal) : spelling.Value;
            var rewritten = SpelledKeyword(text, word, spelling.Index, end, spaced, prosAndCons);
            if (rewritten is not null)
            {
                edits.Add((spelling.Index, end, rewritten));
            }

            if (DotsAhead(text, end) && (rewritten is not null || HasKeywordInName(word)) && LeaderDots().Match(text, end) is { Success: true } dots
                && IsPassword(ValueToken(text, dots.Index + dots.Length)))
            {
                edits.Add((dots.Index, dots.Index + dots.Length, ": "));
            }
        }

        if (text.Contains("```", StringComparison.Ordinal) || text.Contains("~~~", StringComparison.Ordinal))
        {
            AddFencesUnderLabels(text, edits);
        }

        return edits.Count == 0 ? null : RewrittenLines(text, edits, clock);
    }

    // A code fence right under a label ("Password:") is dropped, so the value inside it is the label's next line.
    private static void AddFencesUnderLabels(string text, List<(int Start, int End, string Replacement)> edits)
    {
        var labelStart = -1;
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start);
            end = end < 0 ? text.Length : end;
            var line = text.AsSpan(start, end - start);
            if (labelStart >= 0 && IsFence(line))
            {
                edits.Add((labelStart, labelStart, string.Empty));
                edits.Add((start, Math.Min(text.Length, end + 1), string.Empty));
            }

            labelStart = line.TrimEnd().EndsWith(":", StringComparison.Ordinal) ? start : -1;
            start = end + 1;
        }
    }

    private static bool IsFence(ReadOnlySpan<char> line)
    {
        var trimmed = line.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal) && !trimmed.StartsWith("~~~", StringComparison.Ordinal))
        {
            return false;
        }

        var rest = trimmed.TrimStart(trimmed[0]);
        foreach (var character in rest)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('+' or '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool DotsAhead(string text, int at)
    {
        while (at < text.Length && text[at] is ' ' or '\t')
        {
            at++;
        }

        return at < text.Length && text[at] is '.' or '\u2026';
    }

    private static string? SpelledKeyword(string text, string word, int start, int end, bool spaced, ProsAndConsLines prosAndCons)
    {
        var lower = word.ToLowerInvariant();
        var plain = Unleet(lower);
        if (!string.Equals(plain, lower, StringComparison.Ordinal) || spaced)
        {
            return IsKeywordWord(plain) || IsMisspelledPassword(plain) ? "password" : null;
        }

        // "contra" is also a word of argument ("en contra", "Pros: \u2026 Contra: \u2026"): only before a separator, "es" or
        // qualifying words and ":", and only with a value strong enough to be a password.
        if (lower == "contra")
        {
            var before = Math.Max(0, start - ContraContext);
            var lineStart = text.LastIndexOf('\n', Math.Max(0, start - 1), start - before) + 1;
            return !ContraOpponent().IsMatch(text[Math.Max(before, lineStart)..start]) && !ContraPhrase().IsMatch(text, end)
                && ContraFollower().Match(text, end) is { Success: true } follower
                && IsPassword(ValueToken(text, follower.Index + follower.Length))
                && !prosAndCons.Holds(text, start)
                ? "password"
                : null;
        }

        // A typo or a short form is a keyword only before a separator and a value strong enough to be a password.
        return (IsMisspelledPassword(lower) || ShortPasswordForms.Contains(lower)) && SeparatorAfterWord().Match(text, end) is { Success: true } separator
            && IsPassword(ValueToken(text, separator.Index + separator.Length))
            ? "password"
            : null;
    }

    /// <summary>
    /// Whether a line, with the three lines before it, reads as a list of pros and cons. Worked out once per line: a long
    /// line holding "contra" many times would otherwise be searched again for each one.
    /// </summary>
    private sealed class ProsAndConsLines
    {
        private int _lineStart = -1;
        private int _lineEnd = -1;
        private bool _holds;

        public bool Holds(string text, int at)
        {
            if (at < _lineStart || at > _lineEnd)
            {
                var lineEnd = text.IndexOf('\n', at);
                _lineEnd = lineEnd < 0 ? text.Length : lineEnd;
                _lineStart = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
                var from = _lineStart == 0 ? 0 : _lineStart - 1;
                for (var line = 1; line <= LinesBeforeContra && from > 0; line++)
                {
                    from = text.LastIndexOf('\n', from - 1);
                    from = from < 0 ? 0 : from;
                }

                _holds = ProsAndCons().IsMatch(text.AsSpan(from, _lineEnd - from));
            }

            return _holds;
        }
    }

    private static string ValueToken(string text, int at) => NextToken(text, at).Trim('"', '\'', '`', ',', '}', ')', ']', ';');

    private static string NextToken(string text, int at)
    {
        while (at < text.Length && text[at] is ' ' or '\t')
        {
            at++;
        }

        var start = at;
        while (at < text.Length && at - start < LongestStrictToken && !char.IsWhiteSpace(text[at]))
        {
            at++;
        }

        return text[start..at];
    }

    private static string Unleet(string word) =>
        string.Create(word.Length, word, (span, source) =>
        {
            for (var at = 0; at < source.Length; at++)
            {
                span[at] = source[at] switch { '@' or '4' => 'a', '0' => 'o', '$' or '5' => 's', '3' => 'e', '1' => 'i', _ => source[at] };
            }
        });

    private static bool IsKeywordWord(string word) =>
        word is "password" or "passwd" or "passphrase" or "contrase\u00F1a" or "contrasena" or "clave" or "secret" or "token";

    // Two neighbouring letters of "password", "contrase\u00F1a" or "contrasena" swapped, or a misspelling seen in the wild. A
    // wider edit distance takes the same word in other languages (Passwort) as a typo.
    private static bool IsMisspelledPassword(string word) =>
        KnownMisspellings.Contains(word) || IsSwapOf(word, "password") || IsSwapOf(word, "contrase\u00F1a") || IsSwapOf(word, "contrasena");

    private static bool IsSwapOf(string word, string target)
    {
        if (word.Length != target.Length || string.Equals(word, target, StringComparison.Ordinal))
        {
            return false;
        }

        var first = 0;
        while (word[first] == target[first])
        {
            first++;
        }

        return first + 1 < word.Length && word[first] == target[first + 1] && word[first + 1] == target[first]
            && word.AsSpan(first + 2).SequenceEqual(target.AsSpan(first + 2));
    }

    /// <summary>Each line holding an edit and the lines after it, with the edits applied and every character knowing its origin.</summary>
    private static MappedText RewrittenLines(string text, List<(int Start, int End, string Replacement)> edits, CopyClock clock)
    {
        edits.Sort((first, second) => first.Start.CompareTo(second.Start));
        var rewritten = new MappedText();
        var copiedTo = 0;
        var next = 0;
        foreach (var (editStart, _, _) in edits)
        {
            var from = Math.Max(copiedTo, editStart == 0 ? 0 : text.LastIndexOf('\n', editStart - 1) + 1);
            var to = from;
            for (var line = 0; line <= LinesAfterRewrittenKeyword && to < text.Length; line++)
            {
                var lineEnd = text.IndexOf('\n', to);
                to = lineEnd < 0 ? text.Length : lineEnd + 1;
            }

            if (clock.Spend(Work(to - from)))
            {
                break;
            }

            if (to <= copiedTo)
            {
                continue;
            }

            if (from > copiedTo && rewritten.Length > 0)
            {
                rewritten.Append('\n', from - 1, from);
            }

            for (var at = from; at < to;)
            {
                while (next < edits.Count && edits[next].Start < at)
                {
                    next++;
                }

                if (next < edits.Count && edits[next].Start == at)
                {
                    var (start, end, replacement) = edits[next++];
                    foreach (var character in replacement)
                    {
                        rewritten.Append(character, start, end);
                    }

                    at = Math.Max(at, end);
                    continue;
                }

                rewritten.Append(text[at], at, at + 1);
                at++;
            }

            copiedTo = to;
        }

        return rewritten;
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

    private bool RunDetectors(List<Copy> copies, List<SecretHit> hits, long started)
    {
        try
        {
            foreach (var copy in copies)
            {
                var copyText = new CopyText(copy.Text, copy.Readable);
                var needles = new Needles(copy.Text);
                if (copy.BasicCredential && copy.Text.IndexOf(':', StringComparison.Ordinal) is var colon and >= 0
                    && Keyword.Password.Accepts(copy.Text[(colon + 1)..]))
                {
                    hits.Add(copy.Hit(SecretKind.BasicCredential, 0, copy.Text.Length));
                }

                foreach (var detector in Detectors)
                {
                    if (copy.Detectors == DetectorSet.None || (copy.Detectors == DetectorSet.TokenShapes && !detector.TokenShape) || !detector.MayMatch(needles))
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

    private sealed record Copy(
        string Text, Func<int, int, (int Start, int Length)> ToOriginal, DetectorSet Detectors, bool BasicCredential = false, ReadableText? Readable = null)
    {
        public SecretHit Hit(SecretKind kind, int start, int length)
        {
            var (originalStart, originalLength) = ToOriginal(start, length);
            return new SecretHit(kind, originalStart, originalLength);
        }
    }

    /// <summary>
    /// The scan's clock while the copies are built: read once per <see cref="WorkPerClockReading"/> pieces of work (a piece
    /// being a match, a line or <see cref="CharactersPerWork"/> characters), and stopped for good once the budget has passed.
    /// </summary>
    private sealed class CopyClock(Func<bool> outOfTime)
    {
        private int _work;

        public bool Stopped { get; private set; }

        public bool Spend(int work = 1)
        {
            _work += work;
            if (_work >= WorkPerClockReading)
            {
                _work = 0;
                Stopped |= outOfTime();
            }

            return Stopped;
        }

        public void Stop() => Stopped = true;
    }

    /// <summary>A text built from pieces of another, each character knowing the stretch of the other it stands for.</summary>
    private sealed class MappedText
    {
        private readonly StringBuilder _text = new();
        private readonly List<int> _starts = [];
        private readonly List<int> _ends = [];

        public int Length => _text.Length;

        public string Text => _text.ToString();

        public void Append(char character, int start, int end)
        {
            _text.Append(character);
            _starts.Add(start);
            _ends.Add(end);
        }

        public (int Start, int Length) ToOriginal(int start, int length)
        {
            var first = Math.Clamp(start, 0, _starts.Count - 1);
            var last = Math.Clamp(start + Math.Max(1, length) - 1, first, _ends.Count - 1);
            var from = Math.Min(_starts[first], _starts[last]);
            return (from, Math.Max(_ends[first], _ends[last]) - from);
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
