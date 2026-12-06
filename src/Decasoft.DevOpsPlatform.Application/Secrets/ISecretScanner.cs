using System.Text.Json;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>Finds text that looks like a credential or a configured canary before it is stored, sent or shown (docs/23 §9).</summary>
public interface ISecretScanner
{
    /// <param name="text">Decoded text: JSON goes through <see cref="ScanJson"/>, which scans each decoded string.</param>
    /// <returns>Every hit's kind and place in <paramref name="text"/>, never the matched text. A scan that could not finish is a hit.</returns>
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

    /// <summary>Too long, or out of time, before every detector ran: treated as a secret over the whole text (fail closed).</summary>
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

/// <param name="Start">Offset in the scanned text, in UTF-16 code units, hidden characters included.</param>
public readonly record struct SecretHit(SecretKind Kind, int Start, int Length);

public sealed record SecretScan(IReadOnlyList<SecretHit> Hits)
{
    public static SecretScan Clean { get; } = new([]);

    public bool Found => Hits.Count > 0;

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
    public bool Found => Hits.Count > 0;

    public bool CanaryFound => Hits.Any(hit => hit.Kind == SecretKind.Canary);

    public bool CanaryNotRuledOut => CanaryFound || Hits.Any(hit => hit.Kind == SecretKind.CanarySearchIncomplete);
}
