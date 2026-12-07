using System.Net;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

[TestClass]
public sealed class EncodedTextTests
{
    [TestMethod]
    public void ATokenWithAnEscapedUnderscoreInJsonIsFoundInItsDecodedString()
    {
        var tail = Chars(Alphanumeric, 36, "json-underscore");
        using var json = JsonDocument.Parse("{\"tags\":{\"note\":\"use ghp\\u005f" + tail + "\"}}");

        var scan = Scanner().ScanJson(json.RootElement);

        Assert.Contains(new JsonSecretHit(StringIndex: 2, InPropertyName: false, SecretKind.GitHubToken, Start: 4, Length: 40), scan.Hits);
    }

    [TestMethod]
    public void AnAccountKeyWithEscapedSlashesInJsonIsFound()
    {
        var key = Chars(Base64, 86, "json-slash") + "==";
        using var json = JsonDocument.Parse("{\"connection\":\"DefaultEndpointsProtocol=https;AccountName=stfake;AccountKey=" + key.Replace("/", "\\/", StringComparison.Ordinal) + ";\"}");

        var scan = Scanner().ScanJson(json.RootElement);

        Assert.Contains(SecretKind.ConnectionStringSecret, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    [TestMethod]
    public void ASasSignatureAfterAnEscapedAmpersandInJsonIsFound()
    {
        using var json = JsonDocument.Parse("[\"https://stfake.blob.core.windows.net/c/b?sv=1\\u0026sig=" + Chars(Base64, 40, "json-amp") + "\"]");

        var scan = Scanner().ScanJson(json.RootElement);

        Assert.Contains(SecretKind.SasSignature, scan.Hits.Where(hit => hit.StringIndex == 0).Select(hit => hit.Kind).ToList());
    }

    [TestMethod]
    public void ASecretInAPropertyNameIsFound()
    {
        using var json = JsonDocument.Parse("{\"ghp_" + Chars(Alphanumeric, 36, "json-name") + "\":1}");

        var scan = Scanner().ScanJson(json.RootElement);

        Assert.Contains(new JsonSecretHit(StringIndex: 0, InPropertyName: true, SecretKind.GitHubToken, Start: 0, Length: 40), scan.Hits);
    }

    [TestMethod]
    public void ACanaryInJsonIsReportedAsACanary()
    {
        var canary = Canary("json");
        using var json = JsonDocument.Parse("{\"a\":\"x\",\"b\":[\"" + canary + "\"]}");

        var scan = new SecretScanner(CanarySet.FromValues([canary]), new FakeTimeProvider()).ScanJson(json.RootElement);

        Assert.IsTrue(scan.CanaryFound);
        Assert.Contains(new JsonSecretHit(StringIndex: 3, InPropertyName: false, SecretKind.Canary, Start: 0, Length: canary.Length), scan.Hits);
    }

    [TestMethod]
    public void JsonWithoutSecretsHasNoHits()
    {
        using var json = JsonDocument.Parse("{\"name\":\"vm-01\",\"tags\":{\"owner\":\"team-billing\"},\"count\":3}");

        Assert.IsFalse(Scanner().ScanJson(json.RootElement).Found);
    }

    [TestMethod]
    public void AUrlEncodedSasSignatureIsAHitOverTheWholeText()
    {
        var text = "next=https%3A%2F%2Fstfake.invalid%2Fb%3Fsv%3D1%26sig%3D" + Chars(Alphanumeric, 40, "url-encoded");

        var scan = Scanner().Scan(text);

        Assert.Contains(new SecretHit(SecretKind.SasSignature, 0, text.Length), scan.Hits);
    }

    [TestMethod]
    public void AnHtmlEncodedPasswordIsAHitOverTheWholeText()
    {
        var text = WebUtility.HtmlEncode("{\"password\": \"" + Password("html") + "\"}");

        var scan = Scanner().Scan(text);

        Assert.Contains(new SecretHit(SecretKind.KeywordToken, 0, text.Length), scan.Hits);
    }

    [TestMethod]
    public void AUrlEncodedCanaryIsACanaryOverTheWholeText()
    {
        var canary = Canary("url");
        var text = "q=%" + ((int)canary[0]).ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + canary[1..];

        var scan = new SecretScanner(CanarySet.FromValues([canary]), new FakeTimeProvider()).Scan(text);

        Assert.Contains(new SecretHit(SecretKind.Canary, 0, text.Length), scan.Hits);
    }

    private static SecretScanner Scanner() => new(CanarySet.None, new FakeTimeProvider());
}
