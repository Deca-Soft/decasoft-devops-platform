using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>Finds text that looks like a credential or a configured canary before it is stored, sent or shown (docs/23 §9).</summary>
public interface ISecretScanner
{
    /// <param name="text">Decoded text: JSON goes through <see cref="ScanJson"/>, which scans each decoded string.</param>
    /// <returns>
    /// Every hit's kind and place in <paramref name="text"/>, never the matched text. A scan that could not finish is a hit, and
    /// <see cref="SecretScan.Incomplete"/> says which limit stopped it.
    /// </returns>
    SecretScan Scan(string text);

    /// <returns>The hits in each property name and string value of <paramref name="json"/>, decoded.</returns>
    JsonSecretScan ScanJson(JsonElement json);
}

/// <summary>The number is what a record keeps, so it never changes; each rule family has its own.</summary>
public enum SecretKind
{
    PrivateKey = 1,
    Jwt = 2,
    ConnectionStringSecret = 3,
    SasSignature = 4,
    EntraClientSecret = 5,
    AzureDevOpsPat = 6,
    AzureDevOpsLegacyPat = 7,
    GitHubToken = 8,
    AnthropicKey = 9,
    AwsAccessKeyId = 10,
    AwsSecretAccessKey = 11,
    KeywordToken = 12,
    Canary = 13,

    /// <summary>
    /// Too long, or out of time, before every detector ran: the whole text is refused (fail closed), and the result's
    /// <c>Incomplete</c> says which limit stopped it.
    /// </summary>
    ScanIncomplete = 14,

    /// <summary>The canary search itself did not finish, so a canary is not ruled out.</summary>
    CanarySearchIncomplete = 15,

    AzureKey = 16,
    AuthorizationHeader = 17,
    BasicCredential = 18,
    CommandLinePassword = 19,
    KeyField = 20,
    UrlCredential = 21,
    SqlPassword = 22,
    VendorToken = 23,
}

/// <summary>Why a scan could not finish.</summary>
public enum ScanLimit
{
    /// <summary>Longer than the scanner reads: the same text stops the same way again.</summary>
    TextTooLong = 1,

    /// <summary>Out of time twice: the same text may finish when tried again.</summary>
    OutOfTime = 2,
}

/// <param name="Start">Offset in the scanned text, in UTF-16 code units, hidden characters included.</param>
public readonly record struct SecretHit(SecretKind Kind, int Start, int Length);

public sealed record SecretScan(IReadOnlyList<SecretHit> Hits)
{
    public static SecretScan Clean { get; } = new([]);

    /// <summary>Null when the detectors read the whole text and the canary search read every copy of it.</summary>
    public ScanLimit? Incomplete { get; init; }

    /// <summary>True for an incomplete scan too, so a caller that reads only this still refuses.</summary>
    public bool Found => Hits.Count > 0 || Incomplete is not null;

    /// <summary>A canary reaches text only through the data path, so the caller acts on it apart from other hits (docs/23 §9).</summary>
    public bool CanaryFound => Hits.Any(hit => hit.Kind == SecretKind.Canary);

    public bool CanaryNotRuledOut => CanaryFound || Hits.Any(hit => hit.Kind == SecretKind.CanarySearchIncomplete);
}

/// <param name="StringIndex">
/// Which string of the document, counting property names and string values in document order from 0; <see cref="RawText"/>
/// for a hit in the document's JSON text as written.
/// </param>
/// <param name="Start">Offset in that decoded string, or in the JSON text.</param>
public readonly record struct JsonSecretHit(int StringIndex, bool InPropertyName, SecretKind Kind, int Start, int Length)
{
    public const int RawText = -1;
}

public sealed record JsonSecretScan(IReadOnlyList<JsonSecretHit> Hits)
{
    /// <summary>Null when the raw text and every string were scanned whole; a text too long wins over running out of time.</summary>
    public ScanLimit? Incomplete { get; init; }

    public bool Found => Hits.Count > 0 || Incomplete is not null;

    public bool CanaryFound => Hits.Any(hit => hit.Kind == SecretKind.Canary);

    public bool CanaryNotRuledOut => CanaryFound || Hits.Any(hit => hit.Kind == SecretKind.CanarySearchIncomplete);
}

/// <summary>
/// One caller's refusal codes: a secret found, text too long for the scan, a scan out of time. A hit the scan did find wins
/// over a scan that could not finish, as neither trying again nor shorter text would remove it.
/// </summary>
public sealed record SecretScanRefusal(string SecretFound, string TooLong, string OutOfTime)
{
    /// <returns>Null when the scan finished and found nothing.</returns>
    public string? CodeFor(SecretScan scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        return CodeFor(scan.Found, scan.Incomplete, scan.Hits.Any(hit => IsDefinite(hit.Kind)));
    }

    /// <returns>Null when the scan finished and found nothing.</returns>
    public string? CodeFor(JsonSecretScan scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        return CodeFor(scan.Found, scan.Incomplete, scan.Hits.Any(hit => IsDefinite(hit.Kind)));
    }

    /// <param name="subject">What was scanned, such as "the reason": a name, never the scanned text.</param>
    public void Demand(SecretScan scan, string subject) => ThrowFor(CodeFor(scan), subject);

    /// <param name="subject">What was scanned, such as "the parameters file": a name, never the scanned text.</param>
    public void Demand(JsonSecretScan scan, string subject) => ThrowFor(CodeFor(scan), subject);

    private static bool IsDefinite(SecretKind kind) => kind is not (SecretKind.ScanIncomplete or SecretKind.CanarySearchIncomplete);

    private string? CodeFor(bool found, ScanLimit? incomplete, bool definiteHit) => !found ? null : definiteHit ? SecretFound : incomplete switch
    {
        ScanLimit.TextTooLong => TooLong,
        ScanLimit.OutOfTime => OutOfTime,
        _ => SecretFound,
    };

    private static void ThrowFor(string? code, string subject)
    {
        if (code is not null)
        {
            throw new DomainException(code, DomainErrorKind.Rule, $"The secret scan refused {subject}: {code}.");
        }
    }
}
