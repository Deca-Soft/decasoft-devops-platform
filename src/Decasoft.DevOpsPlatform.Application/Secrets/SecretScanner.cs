using System.Text.RegularExpressions;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>Over-matches on purpose: text withheld by mistake costs a rephrase, a secret let through costs a rotation.</summary>
public sealed partial class SecretScanner(CanarySet canaries, TimeProvider timeProvider) : ISecretScanner
{
    /// <summary>The tool result ceiling of docs/23 §10.</summary>
    public const int MaxTextLength = 65_536;

    public static readonly TimeSpan TimeBudget = TimeSpan.FromMilliseconds(250);

    private const int RegexTimeoutMilliseconds = 200;
    private const int CanaryWindowsPerClockRead = 512;
    private const int KeywordTokenMinimumLength = 16;
    private const double KeywordTokenMinimumEntropy = 3.0;

    private static readonly Detector[] Detectors =
    [
        new(SecretKind.PrivateKey, PrivateKeyBlock()),
        new(SecretKind.Jwt, Jwt()),
        new(SecretKind.ConnectionStringSecret, ConnectionStringSecret(), IsConnectionStringLiteral),
        new(SecretKind.SasSignature, SasSignature()),
        new(SecretKind.EntraClientSecret, EntraClientSecret()),
        new(SecretKind.AzureDevOpsPat, AzureDevOpsPat()),
        new(SecretKind.AzureDevOpsPat, LegacyAzureDevOpsPat()),
        new(SecretKind.GitHubToken, GitHubToken()),
        new(SecretKind.AnthropicKey, AnthropicKey()),
        new(SecretKind.AwsKey, AwsAccessKeyId()),
        new(SecretKind.AwsKey, AwsSecretAccessKey()),
        new(SecretKind.KeywordToken, KeywordToken(), IsHighEntropyToken),
    ];

    private static readonly string[] NotSecretKeySuffixes =
    [
        "name", "id", "ids", "uri", "url", "ref", "reference", "count", "type", "path", "file", "version", "length",
        "expiry", "expires", "expiresat", "expiration", "lifetime", "endpoint", "header", "policy",
    ];

    public SecretScan Scan(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length == 0)
        {
            return SecretScan.Clean;
        }

        if (text.Length > MaxTextLength)
        {
            return new SecretScan([new SecretHit(SecretKind.ScanIncomplete, 0, text.Length)]);
        }

        var started = timeProvider.GetTimestamp();
        var readable = ReadableText.From(text);
        var hits = new List<SecretHit>();

        try
        {
            foreach (var detector in Detectors)
            {
                if (OutOfTime(started))
                {
                    return Incomplete(hits, text);
                }

                foreach (Match match in detector.Pattern.Matches(readable.Text))
                {
                    if (detector.Accept?.Invoke(match) ?? true)
                    {
                        var secret = match.Groups["value"] is { Success: true } value ? value : match;
                        hits.Add(Hit(detector.Kind, readable, secret.Index, secret.Length));
                    }
                }
            }

            if (!FindCanaries(readable, hits, started))
            {
                return Incomplete(hits, text);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return Incomplete(hits, text);
        }

        return new SecretScan([.. hits.Order(HitOrder.Instance)]);
    }

    private bool FindCanaries(ReadableText readable, List<SecretHit> hits, long started)
    {
        var text = readable.Text;
        var reads = 0;

        foreach (var length in canaries.Lengths)
        {
            var start = 0;
            while (start + length <= text.Length)
            {
                if (++reads % CanaryWindowsPerClockRead == 0 && OutOfTime(started))
                {
                    return false;
                }

                var window = text.AsSpan(start, length);
                var space = LastWhiteSpace(window);
                if (space >= 0)
                {
                    start += space + 1;
                    continue;
                }

                if (canaries.Matches(window))
                {
                    hits.Add(Hit(SecretKind.Canary, readable, start, length));
                    start += length;
                    continue;
                }

                start++;
            }
        }

        return true;
    }

    private static int LastWhiteSpace(ReadOnlySpan<char> window)
    {
        for (var index = window.Length - 1; index >= 0; index--)
        {
            if (char.IsWhiteSpace(window[index]))
            {
                return index;
            }
        }

        return -1;
    }

    private bool OutOfTime(long started) => timeProvider.GetElapsedTime(started) > TimeBudget;

    private static SecretScan Incomplete(List<SecretHit> hits, string text) =>
        new([.. hits.Append(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length)).Order(HitOrder.Instance)]);

    private static SecretHit Hit(SecretKind kind, ReadableText readable, int start, int length)
    {
        var (originalStart, originalLength) = readable.Original(start, length);
        return new SecretHit(kind, originalStart, originalLength);
    }

    // A field of a connection string sits next to a ';'; without one, "password = x" is a setting the keyword detector reads.
    private static bool IsConnectionStringLiteral(Match match)
    {
        var value = match.Groups["value"].Value.Trim();
        return (match.Groups["lead"].Success || match.Groups["trail"].Success)
            && value.Length > 0
            && value[0] is not ('{' or '<' or '$' or '%' or '[')
            && value.Distinct().Skip(1).Any();
    }

    private static bool IsHighEntropyToken(Match match)
    {
        var suffix = match.Groups["suffix"].Value.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(".", string.Empty, StringComparison.Ordinal);
        if (NotSecretKeySuffixes.Any(word => suffix.EndsWith(word, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var value = match.Groups["value"].Value;
        return value.Length >= KeywordTokenMinimumLength
            && value.Any(char.IsAsciiLetter)
            && value.Any(char.IsAsciiDigit)
            && Entropy(value) >= KeywordTokenMinimumEntropy;
    }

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

    private sealed record Detector(SecretKind Kind, Regex Pattern, Func<Match, bool>? Accept = null);

    private sealed class HitOrder : IComparer<SecretHit>
    {
        public static readonly HitOrder Instance = new();

        public int Compare(SecretHit x, SecretHit y) =>
            x.Start != y.Start ? x.Start.CompareTo(y.Start) : x.Kind.CompareTo(y.Kind);
    }

    // An unterminated block is still a key: the rest of the text is taken.
    [GeneratedRegex(@"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----[\s\S]*?(?:-----END (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----|\z)", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])eyJ[A-Za-z0-9_-]{5,}\.eyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]*", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex Jwt();

    [GeneratedRegex(@"(?<lead>;\s*)?(?:Password|Pwd|AccountKey|SharedAccessKey)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^;\s""']+))(?<trail>\s*;)?",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex ConnectionStringSecret();

    [GeneratedRegex(@"[?&]sig=(?<value>[A-Za-z0-9%+/=]{16,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex SasSignature();

    [GeneratedRegex(@"(?<![A-Za-z0-9_~.-])[A-Za-z0-9_~.-]{3}[0-9]Q~[A-Za-z0-9_~.-]{31,34}(?![A-Za-z0-9_~.-])", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex EntraClientSecret();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z0-9]{76}AZDO[A-Za-z0-9]{4}(?![A-Za-z0-9])", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex AzureDevOpsPat();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[a-z2-7]{52}(?![A-Za-z0-9])", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex LegacyAzureDevOpsPat();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?:gh[pousr]_[A-Za-z0-9]{36,251}|github_pat_[A-Za-z0-9_]{70,255})(?![A-Za-z0-9_])", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])sk-ant-[A-Za-z0-9_-]{20,}", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex AnthropicKey();

    [GeneratedRegex(@"(?<![A-Z0-9])(?:AKIA|ASIA|ABIA|ACCA)[A-Z0-9]{16}(?![A-Z0-9])", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex AwsAccessKeyId();

    [GeneratedRegex(@"aws_?secret_?access_?key[""']?\s*(?::|=>|=)\s*[""']?(?<value>[A-Za-z0-9/+=]{40})(?![A-Za-z0-9/+=])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex AwsSecretAccessKey();

    [GeneratedRegex(@"(?:password|passwd|pwd|passphrase|secret|token|api[_-]?key|access[_-]?key|private[_-]?key|credentials?)(?<suffix>[A-Za-z0-9_.-]{0,32}?)[""']?\s*(?::|=>|=)\s*[""']?(?<value>[A-Za-z0-9+/=_.~-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeoutMilliseconds)]
    private static partial Regex KeywordToken();
}
