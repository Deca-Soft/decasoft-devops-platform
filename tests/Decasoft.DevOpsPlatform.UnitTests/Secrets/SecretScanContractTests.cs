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
    public void TheScanResultHoldsNoTextOfItsOwn()
    {
        var fields = typeof(SecretScan).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        foreach (var field in fields)
        {
            Assert.AreEqual(typeof(IReadOnlyList<SecretHit>), field.FieldType, field.Name);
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
            new[] { new SecretHit(SecretKind.AwsKey, 0, key.Length), new SecretHit(SecretKind.GitHubToken, key.Length + 1, token.Length) },
            scan.Hits.ToArray());
    }
}
