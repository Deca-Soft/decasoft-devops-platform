using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Security.Utilities;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

// Built at run time, so no sample sits in the source in a shape a push scanner would flag.
internal static class FakeSecrets
{
    public const string Alphanumeric = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    public const string Base64 = Alphanumeric + "+/";
    public const string Base64Url = Alphanumeric + "-_";
    public const string LowerBase32 = "abcdefghijklmnopqrstuvwxyz234567";
    public const string UpperBase32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    public const string EntraSecretAlphabet = Alphanumeric + "_~.-";
    public const string Hex = "0123456789abcdef";
    public const string UpperHex = "0123456789ABCDEF";

    /// <summary>The same characters for the same seed on every run.</summary>
    public static string Chars(string alphabet, int count, string seed)
    {
        var text = new StringBuilder(count);
        for (var block = 0; text.Length < count; block++)
        {
            foreach (var value in SHA256.HashData(Encoding.UTF8.GetBytes($"{seed}:{block}")))
            {
                if (text.Length < count)
                {
                    text.Append(alphabet[value % alphabet.Length]);
                }
            }
        }

        return text.ToString();
    }

    public static string Canary(string seed) => "canary-" + Chars(Alphanumeric, 24, "canary:" + seed);

    /// <summary>A password of the kind people type: letters, digits and symbols.</summary>
    public static string Password(string seed) => "Xk9#" + Chars(Alphanumeric, 6, seed) + "$vL7!qR4@zT6wQ";

    public static string Base64Of(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    public static string Utf16Base64Of(string text) => Convert.ToBase64String(Encoding.Unicode.GetBytes(text));

    public static string Base32Of(string text)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var encoded = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var value in Encoding.UTF8.GetBytes(text))
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                encoded.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            encoded.Append(alphabet[(buffer << (5 - bits)) & 31]);
        }

        return encoded.ToString();
    }

    /// <summary>A key in the shape Microsoft gives <typeparamref name="TKey"/>, checksum included, made by Microsoft's own generator.</summary>
    public static string MicrosoftKey<TKey>()
        where TKey : RegexPattern, IIdentifiableKey, new()
    {
        var shape = new TKey();
        var pattern = new Regex(shape.Pattern.Replace("(?P<", "(?<", StringComparison.Ordinal), shape.RegexOptions);
        var seed = shape.ChecksumSeeds.First();
        var signature = shape.Signatures!.First();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var key = shape.EncodeForUrl
                ? IdentifiableSecrets.GenerateUrlSafeBase64Key(seed, shape.KeyLength, signature, elidePadding: false)
                : IdentifiableSecrets.GenerateStandardBase64Key(seed, shape.KeyLength, signature);
            if (pattern.IsMatch(key))
            {
                return key;
            }
        }

        throw new InvalidOperationException($"No key in the shape of {typeof(TKey).Name}.");
    }

    /// <summary>A common annotated security key (CASK) with a valid checksum, as Azure OpenAI, AI Services and Azure DevOps issue.</summary>
    public static string CaskKey(string providerSignature, bool longForm)
    {
        var key = IdentifiableSecrets.GenerateCommonAnnotatedKey(providerSignature, true, null, null, longForm, null);
        return IdentifiableSecrets.TryValidateCommonAnnotatedKey(key, providerSignature)
            ? key
            : throw new InvalidOperationException("The generated key did not validate.");
    }
}

/// <summary>Every reading of the clock moves it on, as a slow scan would.</summary>
internal sealed class SteppingTimeProvider(TimeSpan step) : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Add(ref _ticks, step.Ticks);
}

internal static class StoppedScanners
{
    /// <summary>The real scanner on a clock that passes the whole budget at every reading, so each scan runs out of time.</summary>
    public static SecretScanner OutOfTime(CanarySet? canaries = null) =>
        new(canaries ?? CanarySet.None, new SteppingTimeProvider(SecretScanner.TimeBudget * 2));
}

/// <summary>Names a <c>DataRow</c> can carry for the scanners a caller's refusal codes are checked against.</summary>
internal static class ScanAnswers
{
    public const string Finishing = "a scan that finishes";
    public const string Secret = "a hit in every scan";
    public const string OutOfTime = "a scan out of time";
    public const string TooLong = "a scan answering too long";

    public static ISecretScanner Scanner(string answer, CanarySet? canaries = null) => answer switch
    {
        Finishing => new SecretScanner(canaries ?? CanarySet.None, new FakeTimeProvider()),
        Secret => new SecretEverywhere(),
        OutOfTime => StoppedScanners.OutOfTime(canaries),
        TooLong => new TooLongEverywhere(),
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, "No scanner answers this way."),
    };
}

/// <summary>
/// Answers every scan as the scanner answers text longer than it reads. The callers never pass it text that long, so this
/// stands in for the real scanner.
/// </summary>
internal sealed class TooLongEverywhere : ISecretScanner
{
    public SecretScan Scan(string text) => new([new SecretHit(SecretKind.ScanIncomplete, 0, text.Length)]) { Incomplete = ScanLimit.TextTooLong };

    public JsonSecretScan ScanJson(JsonElement json) =>
        new([new JsonSecretHit(JsonSecretHit.RawText, false, SecretKind.ScanIncomplete, 0, json.GetRawText().Length)]) { Incomplete = ScanLimit.TextTooLong };
}
