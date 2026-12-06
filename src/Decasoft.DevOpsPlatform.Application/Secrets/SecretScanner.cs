using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>
/// Leans to a hit wherever a rule has to choose: text withheld by mistake costs a rephrase, a secret let through costs a
/// rotation. The canary search runs first and over the whole text, so no length cut or time budget hides a canary.
/// </summary>
public sealed partial class SecretScanner(CanarySet canaries, TimeProvider timeProvider) : ISecretScanner
{
    /// <summary>The assistant message ceiling of docs/23 §6, the largest text the platform scans.</summary>
    public const int MaxTextLength = 256 * 1024;

    public static readonly TimeSpan TimeBudget = TimeSpan.FromMilliseconds(250);

    private const int RegexTimeoutMilliseconds = 200;
    private const int MinimumPasswordLength = 8;
    private const double MinimumPasswordEntropy = 2.5;
    private const int MinimumStrongLength = 16;
    private const double MinimumStrongEntropy = 3.5;

    private static readonly Detector[] Detectors =
    [
        new(SecretKind.PrivateKey, PrivateKeyBlock()),
        new(SecretKind.Jwt, Jwt()),
        new(SecretKind.ConnectionStringSecret, ConnectionStringSecret(), IsConnectionStringValue),
        new(SecretKind.SasSignature, SasSignature()),
        new(SecretKind.EntraClientSecret, EntraClientSecret()),
        new(SecretKind.AzureDevOpsPat, AzureDevOpsPat()),
        new(SecretKind.AzureDevOpsLegacyPat, LegacyAzureDevOpsPat()),
        new(SecretKind.GitHubToken, GitHubToken()),
        new(SecretKind.AnthropicKey, AnthropicKey()),
        new(SecretKind.AwsAccessKeyId, AwsAccessKeyId()),
        new(SecretKind.AwsSecretAccessKey, AwsSecretAccessKey()),
        new(SecretKind.KeywordToken, KeywordToken(), IsKeywordValue),
        new(SecretKind.KeyField, KeyField(), match => IsStrong(ValueOf(match))),
        new(SecretKind.AzureKey, AzureKey(), match => HasMixedAlphabet(match.Groups["value"].Value)),
        new(SecretKind.AuthorizationHeader, AuthorizationHeader()),
        new(SecretKind.CommandLinePassword, CommandLinePassword(), match => IsPassword(ValueOf(match))),
    ];

    private static readonly string[] NameSuffixes =
    [
        "name", "id", "ids", "uri", "url", "ref", "reference", "count", "type", "path", "file", "version", "length",
        "expiry", "expires", "expiresat", "expiration", "lifetime", "endpoint", "header", "policy",
    ];

    private static readonly HashSet<string> PlaceholderWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "changeme", "password", "secret", "token", "none", "null", "nil", "empty", "redacted", "todo", "tbd", "example",
        "sample", "placeholder", "yourpassword", "your-password", "mypassword", "xxxxxxxx",
    };

    public SecretScan Scan(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length == 0)
        {
            return SecretScan.Clean;
        }

        var hits = new List<SecretHit>();
        ScanInto(text, hits, timeProvider.GetTimestamp(), decodeCopies: true);
        return new SecretScan([.. hits.Distinct().Order(HitOrder.Instance)]);
    }

    public JsonSecretScan ScanJson(JsonElement json)
    {
        var hits = new List<JsonSecretHit>();
        var index = 0;
        Walk(json);
        return new JsonSecretScan(hits);

        void Walk(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        Add(property.Name, inPropertyName: true);
                        Walk(property.Value);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                    {
                        Walk(item);
                    }

                    break;
                case JsonValueKind.String:
                    Add(element.GetString()!, inPropertyName: false);
                    break;
                default:
                    break;
            }
        }

        void Add(string text, bool inPropertyName)
        {
            hits.AddRange(Scan(text).Hits.Select(hit => new JsonSecretHit(index, inPropertyName, hit.Kind, hit.Start, hit.Length)));
            index++;
        }
    }

    private void ScanInto(string text, List<SecretHit> hits, long started, bool decodeCopies)
    {
        var readable = ReadableText.From(text);

        if (!canaries.Search(readable.Text, (start, length) => hits.Add(Hit(SecretKind.Canary, readable, start, length)), () => OutOfTime(started)))
        {
            hits.Add(new SecretHit(SecretKind.CanarySearchIncomplete, 0, text.Length));
        }

        if (text.Length > MaxTextLength || !RunDetectors(readable, hits, started, decodeCopies))
        {
            hits.Add(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length));
            return;
        }

        if (decodeCopies)
        {
            ScanDecodedCopies(text, hits, started);
        }
    }

    private bool RunDetectors(ReadableText readable, List<SecretHit> hits, long started, bool decodeNested)
    {
        try
        {
            foreach (var detector in Detectors)
            {
                if (OutOfTime(started))
                {
                    return false;
                }

                foreach (Match match in detector.Pattern.Matches(readable.Text))
                {
                    if (OutOfTime(started))
                    {
                        return false;
                    }

                    if (detector.Accept?.Invoke(match) ?? true)
                    {
                        var (start, length) = SpanOf(match);
                        hits.Add(Hit(detector.Kind, readable, start, length));
                    }
                }
            }

            foreach (Match match in BasicCredential().Matches(readable.Text))
            {
                var value = match.Groups["value"];
                if (decodeNested && BasicCredentialHolds(value.Value, started) is { } kind)
                {
                    hits.Add(Hit(kind, readable, value.Index, value.Length));
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }

        return true;
    }

    // A secret encoded for transport shows only once decoded; the hit covers the whole field, the place inside being lost.
    private void ScanDecodedCopies(string text, List<SecretHit> hits, long started)
    {
        var copies = new HashSet<string>(StringComparer.Ordinal);
        if (text.Contains('%', StringComparison.Ordinal))
        {
            copies.Add(UrlDecoded(text));
        }

        if (text.Contains('&', StringComparison.Ordinal))
        {
            copies.Add(WebUtility.HtmlDecode(text));
            copies.Add(WebUtility.HtmlDecode(UrlDecoded(text)));
        }

        copies.Remove(text);
        foreach (var copy in copies)
        {
            var inner = new List<SecretHit>();
            ScanInto(copy, inner, started, decodeCopies: false);
            hits.AddRange(inner.Select(hit => hit.Kind).Distinct().Select(kind => new SecretHit(kind, 0, text.Length)));
        }
    }

    private SecretKind? BasicCredentialHolds(string encoded, long started)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(encoded);
        }
        catch (FormatException)
        {
            return null;
        }

        var decoded = Encoding.UTF8.GetString(bytes);
        var inner = new List<SecretHit>();
        ScanInto(decoded, inner, started, decodeCopies: false);
        if (inner.Any(hit => hit.Kind == SecretKind.Canary))
        {
            return SecretKind.Canary;
        }

        var colon = decoded.IndexOf(':', StringComparison.Ordinal);
        return inner.Count > 0 || (colon >= 0 && IsPassword(decoded[(colon + 1)..])) ? SecretKind.BasicCredential : null;
    }

    private bool OutOfTime(long started) => timeProvider.GetElapsedTime(started) > TimeBudget;

    private static SecretHit Hit(SecretKind kind, ReadableText readable, int start, int length)
    {
        var (originalStart, originalLength) = readable.Original(start, length);
        return new SecretHit(kind, originalStart, originalLength);
    }

    private static (int Start, int Length) SpanOf(Match match)
    {
        if (match.Groups["value"] is not { Success: true } value)
        {
            return (match.Index, match.Length);
        }

        var text = value.Value;
        var end = text.Length;
        while (end > 0 && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        if (IsUnquoted(match) && end > 1 && text[end - 1] == '.')
        {
            end--;
        }

        return (value.Index, end);
    }

    private static string ValueOf(Match match) =>
        match.Groups["value"] is { Success: true } value ? value.Value[..SpanOf(match).Length] : match.Value;

    private static bool IsUnquoted(Match match)
    {
        var value = match.Groups["value"];
        return value.Index == match.Index || match.Value[value.Index - match.Index - 1] is not ('"' or '\'' or '{');
    }

    private static bool IsConnectionStringValue(Match match)
    {
        var value = ValueOf(match).Trim();
        return (match.Groups["lead"].Success || match.Groups["trail"].Success)
            && value.Length > 0
            && !IsPlaceholder(value)
            && !(match.Value.Contains('{', StringComparison.Ordinal) && PlaceholderName().IsMatch(value))
            && value.Distinct().Skip(1).Any();
    }

    // A name-like key ("passwordName") still hides a secret when the value is one by its own look.
    private static bool IsKeywordValue(Match match)
    {
        var value = ValueOf(match);
        var suffix = match.Groups["suffix"].Value.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(".", string.Empty, StringComparison.Ordinal);

        return NameSuffixes.Any(word => suffix.EndsWith(word, StringComparison.OrdinalIgnoreCase)) ? IsStrong(value) : IsPassword(value);
    }

    private static bool IsPassword(string value)
    {
        value = value.Trim();
        return value.Length >= MinimumPasswordLength
            && !IsPlaceholder(value)
            && !UrlWithoutCredentials().IsMatch(value)
            && Classes(value, countSeparators: true) >= 2
            && Entropy(value) >= MinimumPasswordEntropy;
    }

    private static bool IsStrong(string value)
    {
        value = value.Trim();
        return value.Length >= MinimumStrongLength
            && !IsPlaceholder(value)
            && !UrlWithoutCredentials().IsMatch(value)
            && Classes(value, countSeparators: false) >= 3
            && Entropy(value) >= MinimumStrongEntropy;
    }

    private static bool IsPlaceholder(string value) => PlaceholderWords.Contains(value) || PlaceholderShape().IsMatch(value);

    private static bool HasMixedAlphabet(string value) =>
        value.Any(char.IsAsciiDigit) && value.Any(char.IsAsciiLetterUpper) && value.Any(char.IsAsciiLetterLower);

    // Separators ("-", "_", ".", "/", ":") join the words of a name; in a password any symbol counts.
    private static int Classes(string value, bool countSeparators) =>
        (value.Any(char.IsLower) ? 1 : 0)
        + (value.Any(char.IsUpper) ? 1 : 0)
        + (value.Any(char.IsDigit) ? 1 : 0)
        + (value.Any(character => !char.IsLetterOrDigit(character) && (countSeparators || character is not ('-' or '_' or '.' or '/' or ':'))) ? 1 : 0);

    private static double Entropy(string value)
    {
        var counts = new Dictionary<char, int>();
        foreach (var character in value)
        {
            counts[character] = counts.GetValueOrDefault(character) + 1;
        }

        return counts.Values.Sum(count =>
        {
            var share = (double)count / value.Length;
            return -share * Math.Log2(share);
        });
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

    private sealed record Detector(SecretKind Kind, Regex Pattern, Func<Match, bool>? Accept = null);

    private sealed class HitOrder : IComparer<SecretHit>
    {
        public static readonly HitOrder Instance = new();

        public int Compare(SecretHit x, SecretHit y) =>
            x.Start != y.Start ? x.Start.CompareTo(y.Start) : x.Kind.CompareTo(y.Kind);
    }

    // An unterminated block is still a key: the rest of the text is taken.
    [GeneratedRegex(@"-----BEGIN[ \t]+(?:[A-Z0-9]+[ \t]+)*PRIVATE[ \t]+KEY(?:[ \t]+BLOCK)?-----[\s\S]*?(?:-----END[ \t]+(?:[A-Z0-9]+[ \t]+)*PRIVATE[ \t]+KEY(?:[ \t]+BLOCK)?-----|\z)|PuTTY-User-Key-File-[0-9]+:[\s\S]*?(?:Private-MAC:[ \t]*[0-9A-F]+|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])eyJ[A-Za-z0-9_-]{5,}\.eyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]*", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex Jwt();

    // ODBC quotes a value in braces and escapes a closing brace by doubling it.
    [GeneratedRegex(@"(?<lead>;\s*)?(?:Password|Pwd|AccountKey|SharedAccessKey)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|\{(?<value>(?:[^}]|\}\})*)\}|(?<value>[^;""'{\r\n][^;\r\n]*))(?<trail>\s*;)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex ConnectionStringSecret();

    [GeneratedRegex(@"[?&]sig=(?<value>[A-Za-z0-9%+/=]{16,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex SasSignature();

    [GeneratedRegex(@"(?<![A-Za-z0-9_~.-])[A-Za-z0-9_~.-]{3}[0-9]Q~[A-Za-z0-9_~.-]{31,34}(?![A-Za-z0-9_~.-])", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex EntraClientSecret();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z0-9]{76}AZDO[A-Za-z0-9]{4}(?![A-Za-z0-9])", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex AzureDevOpsPat();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[a-z2-7]{52}(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex LegacyAzureDevOpsPat();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?:gh[pousr]_[A-Za-z0-9]{36,251}|github_pat_[A-Za-z0-9_]{70,255})(?![A-Za-z0-9_])", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])sk-ant-[A-Za-z0-9_-]{20,}", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex AnthropicKey();

    [GeneratedRegex(@"(?<![A-Z0-9])(?:AKIA|ASIA|ABIA|ACCA)[A-Z0-9]{16}(?![A-Z0-9])", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex AwsAccessKeyId();

    [GeneratedRegex(@"aws_?secret_?access_?key[""']?\s*(?::|=>|=)\s*[""']?(?<value>[A-Za-z0-9/+=]{40})(?![A-Za-z0-9/+=])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex AwsSecretAccessKey();

    [GeneratedRegex(@"(?:password|passwd|pwd|passphrase|secret|token|api[_-]?key|access[_-]?key|private[_-]?key|account[_-]?key|primary[_-]?key|secondary[_-]?key|master[_-]?key|credentials?)(?<suffix>[A-Za-z0-9_.-]{0,32}?)(?:[""']?\s*(?::|=>|=)\s*|\s+(?:is|was)\s+)(?:""(?<value>[^""\r\n]*)""|'(?<value>[^'\r\n]*)'|(?<value>[^\s""',;]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex KeywordToken();

    [GeneratedRegex(@"(?<![A-Za-z0-9])key(?<suffix>[A-Za-z0-9_.-]{0,32}?)[""']?\s*(?::|=>|=)\s*(?:""(?<value>[^""\r\n]*)""|'(?<value>[^'\r\n]*)'|(?<value>[^\s""',;]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex KeyField();

    // Azure returns its keys (storage, Service Bus, Cosmos DB) as 44, 64 or 88 base64 characters in a "value" or "*key" field.
    [GeneratedRegex(@"(?:value|key)\w{0,24}[""']?\s*(?::|=)\s*[""']?(?<value>[A-Za-z0-9+/]{86}==|[A-Za-z0-9+/]{43}=|[A-Za-z0-9+/]{64})(?![A-Za-z0-9+/=])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex AzureKey();

    [GeneratedRegex(@"Authorization[""']?\s*[:=]\s*[""']?(?:Basic|Bearer|Token|Digest|SharedKey)\s+(?<value>[^\s""',;]{16,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex AuthorizationHeader();

    [GeneratedRegex(@"\bBasic\s+(?<value>[A-Za-z0-9+/]{8,}={0,2})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex BasicCredential();

    // sqlcmd and bcp take -P; MySQL clients take -p with the password attached, or after a space on their own command line.
    [GeneratedRegex(@"(?:(?<![\w-])(?:-P|--password)(?:\s+|=)|(?<![\w-])-p(?=[^\s""'=:-])|\b(?:mysql|mysqldump|mysqladmin|mariadb)\b[^\r\n]*?\s-p\s+)(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""']+))", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex CommandLinePassword();

    [GeneratedRegex(@"^(?:\{\{?[A-Za-z_][A-Za-z_.\- ]*\}\}?|<[A-Za-z_][A-Za-z0-9_.\- ]*>|\$\([A-Za-z_][A-Za-z0-9_.]*\)|\$\{[A-Za-z_][A-Za-z0-9_.:\-]*\}|%[A-Za-z_][A-Za-z0-9_]*%)$", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex PlaceholderShape();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z_.\- ]*$", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex PlaceholderName();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*://[^@\s]*$", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex UrlWithoutCredentials();
}
