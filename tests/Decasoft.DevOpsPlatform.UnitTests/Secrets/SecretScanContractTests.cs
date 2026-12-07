using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

[TestClass]
public sealed class SecretScanContractTests
{
    [TestMethod]
    public void AHitCarriesOnlyItsKindAndOffsets()
    {
        var names = typeof(SecretHit).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(property => property.Name)
            .Order(StringComparer.Ordinal);

        Assert.AreEqual("Kind,Length,Start", string.Join(',', names));
        Assert.IsEmpty(typeof(SecretHit).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(field => field.FieldType != typeof(SecretKind) && field.FieldType != typeof(int))
            .ToList());
    }

    [TestMethod]
    public void AJsonHitCarriesOnlyWhereItIsAndItsKind()
    {
        var types = typeof(JsonSecretHit).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(field => field.FieldType)
            .Distinct()
            .ToList();

        Assert.IsEmpty(types.Where(type => type != typeof(SecretKind) && type != typeof(int) && type != typeof(bool)).ToList());
    }

    [TestMethod]
    public void TheScanResultsHoldNoTextOfTheirOwn()
    {
        foreach (var field in typeof(SecretScan).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            Assert.AreEqual(typeof(IReadOnlyList<SecretHit>), field.FieldType, field.Name);
        }

        foreach (var field in typeof(JsonSecretScan).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            Assert.AreEqual(typeof(IReadOnlyList<JsonSecretHit>), field.FieldType, field.Name);
        }
    }

    // A kind is stored and audited by its number: renumbering one would change what earlier records say.
    [TestMethod]
    public void EachKindKeepsItsNumber()
    {
        var pinned = new Dictionary<SecretKind, int>
        {
            [SecretKind.PrivateKey] = 1,
            [SecretKind.Jwt] = 2,
            [SecretKind.ConnectionStringSecret] = 3,
            [SecretKind.SasSignature] = 4,
            [SecretKind.EntraClientSecret] = 5,
            [SecretKind.AzureDevOpsPat] = 6,
            [SecretKind.AzureDevOpsLegacyPat] = 7,
            [SecretKind.GitHubToken] = 8,
            [SecretKind.AnthropicKey] = 9,
            [SecretKind.AwsAccessKeyId] = 10,
            [SecretKind.AwsSecretAccessKey] = 11,
            [SecretKind.KeywordToken] = 12,
            [SecretKind.Canary] = 13,
            [SecretKind.ScanIncomplete] = 14,
            [SecretKind.CanarySearchIncomplete] = 15,
            [SecretKind.AzureKey] = 16,
            [SecretKind.AuthorizationHeader] = 17,
            [SecretKind.BasicCredential] = 18,
            [SecretKind.CommandLinePassword] = 19,
            [SecretKind.KeyField] = 20,
            [SecretKind.UrlCredential] = 21,
            [SecretKind.SqlPassword] = 22,
            [SecretKind.VendorToken] = 23,
        };

        Assert.HasCount(pinned.Count, Enum.GetValues<SecretKind>());
        foreach (var (kind, number) in pinned)
        {
            Assert.AreEqual(number, (int)kind, kind.ToString());
        }
    }

    [TestMethod]
    public void NothingTheScanReturnsShowsTheMatchedValue()
    {
        var canary = Canary("contract");
        var token = "ghp_" + Chars(Alphanumeric, 36, "contract");
        var scanner = new SecretScanner(CanarySet.FromValues([canary]), new FakeTimeProvider());

        var scan = scanner.Scan($"first {token} then {canary}");

        Assert.HasCount(2, scan.Hits);
        foreach (var shown in scan.Hits.Select(hit => hit.ToString()).Append(scan.ToString()))
        {
            Assert.DoesNotContain(token, shown);
            Assert.DoesNotContain(canary, shown);
            Assert.DoesNotContain(token[4..20], shown);
        }
    }

    [TestMethod]
    public void HitsAreInTextOrder()
    {
        var token = "ghp_" + Chars(Alphanumeric, 36, "order");
        var key = "AKIA" + Chars(UpperBase32, 16, "order");

        var scan = new SecretScanner(CanarySet.None, new FakeTimeProvider()).Scan(key + " " + token);

        CollectionAssert.AreEqual(
            new[] { new SecretHit(SecretKind.AwsAccessKeyId, 0, key.Length), new SecretHit(SecretKind.GitHubToken, key.Length + 1, token.Length) },
            scan.Hits.ToArray());
    }
}
