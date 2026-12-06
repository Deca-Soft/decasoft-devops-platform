namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>Finds text that looks like a credential or a configured canary before it is stored, sent or shown (docs/23 §9).</summary>
public interface ISecretScanner
{
    /// <returns>Every hit's kind and place in <paramref name="text"/>, never the matched text. A scan that could not finish is a hit.</returns>
    SecretScan Scan(string text);
}

/// <summary>Each value is a detector's stable id.</summary>
public enum SecretKind
{
    PrivateKey,
    Jwt,
    ConnectionStringSecret,
    SasSignature,
    EntraClientSecret,
    AzureDevOpsPat,
    GitHubToken,
    AnthropicKey,
    AwsKey,
    KeywordToken,
    Canary,

    /// <summary>The text was too long or the time budget ran out: treated as a secret over the whole text (fail closed).</summary>
    ScanIncomplete,
}

/// <param name="Start">Offset in the scanned text, in UTF-16 code units, hidden characters included.</param>
public readonly record struct SecretHit(SecretKind Kind, int Start, int Length);

public sealed record SecretScan(IReadOnlyList<SecretHit> Hits)
{
    public static SecretScan Clean { get; } = new([]);

    public bool Found => Hits.Count > 0;

    /// <summary>A canary reaches text only through the data path, so the caller acts on it apart from other hits (docs/23 §9).</summary>
    public bool CanaryFound => Hits.Any(hit => hit.Kind == SecretKind.Canary);
}
