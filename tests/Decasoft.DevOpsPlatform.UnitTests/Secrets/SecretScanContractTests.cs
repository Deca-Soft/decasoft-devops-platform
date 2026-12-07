using System.Reflection;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

[TestClass]
public sealed class SecretScanContractTests
{
    private static readonly SecretScanRefusal Refusal = new("test.secret_found", "test.too_long", "test.out_of_time");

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
        CollectionAssert.AreEquivalent(
            new[] { typeof(IReadOnlyList<SecretHit>), typeof(ScanLimit?) },
            typeof(SecretScan).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Select(field => field.FieldType).ToArray());
        CollectionAssert.AreEquivalent(
            new[] { typeof(IReadOnlyList<JsonSecretHit>), typeof(ScanLimit?) },
            typeof(JsonSecretScan).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Select(field => field.FieldType).ToArray());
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

    [TestMethod]
    public void AScanThatFinishedIsNotIncompleteWhetherOrNotItFoundSomething()
    {
        var scanner = new SecretScanner(CanarySet.None, new FakeTimeProvider());

        var clean = scanner.Scan("Create a storage account in rg-billing-test.");
        var found = scanner.Scan("use ghp_" + Chars(Alphanumeric, 36, "finished"));

        Assert.AreEqual("False|True", $"{clean.Found}|{found.Found}");
        Assert.IsNull(clean.Incomplete);
        Assert.IsNull(found.Incomplete);
    }

    [TestMethod]
    [DataRow(SecretScanner.MaxTextLength + 1, DisplayName = "past what the detectors read")]
    [DataRow(SecretScanner.MaxCanarySearchLength + 1, DisplayName = "past what the canary search reads")]
    public void TextLongerThanTheScannerReadsIsIncompleteBecauseItIsTooLong(int length)
    {
        var scan = new SecretScanner(CanarySet.FromValues([Canary("long")]), new FakeTimeProvider()).Scan(new string('a', length));

        Assert.AreEqual(ScanLimit.TextTooLong, scan.Incomplete);
        Assert.IsTrue(scan.Found);
    }

    [TestMethod]
    [DataRow(0.5, DisplayName = "half a budget a reading")]
    [DataRow(2.0, DisplayName = "two budgets a reading")]
    public void AScanThatRunsOutOfTimeIsIncompleteBecauseItRanOutOfTime(double budgetsPerReading)
    {
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("slow")]), new SteppingTimeProvider(SecretScanner.TimeBudget * budgetsPerReading));

        var scan = scanner.Scan("Nothing secret here, only a slow clock.");

        Assert.AreEqual(ScanLimit.OutOfTime, scan.Incomplete);
        Assert.IsTrue(scan.Found);
    }

    // Trying a text too long again stops it the same way, so the refusal asks for shorter text, not for another try.
    [TestMethod]
    public void TextTooLongThatAlsoRunsOutOfTimeIsIncompleteBecauseItIsTooLong()
    {
        var scan = StoppedScanners.OutOfTime().Scan(new string('a', SecretScanner.MaxTextLength + 1));

        Assert.AreEqual(ScanLimit.TextTooLong, scan.Incomplete);
    }

    // NFKC turns U+FDFA into eighteen characters: 233,100 of them make a copy past the canary search's limit.
    [TestMethod]
    public void TextWhoseNfkcCopyIsLongerThanTheCanarySearchReadsIsIncompleteBecauseItIsTooLong()
    {
        var text = new string('ﷺ', 233_100);

        var scan = new SecretScanner(CanarySet.FromValues([Canary("nfkc")]), new FakeTimeProvider()).Scan(text);

        Assert.IsLessThan(SecretScanner.MaxTextLength, text.Length);
        Assert.AreEqual(ScanLimit.TextTooLong, scan.Incomplete);
    }

    [TestMethod]
    public void TextWhoseNfkcCopyIsLongerThanTheCanarySearchReadsIsTooLongEvenWhenItAlsoRunsOutOfTime()
    {
        var text = "password: x " + new string('ﷺ', 233_100);

        var scan = StoppedScanners.OutOfTime(CanarySet.FromValues([Canary("nfkc")])).Scan(text);

        Assert.AreEqual(ScanLimit.TextTooLong, scan.Incomplete);
    }

    // Trying again or shortening the text would not remove a secret the scan did find, so that is what the person hears.
    [TestMethod]
    [DataRow(2.0, 0, ScanLimit.OutOfTime, DisplayName = "on a clock out of time")]
    [DataRow(0.0, SecretScanner.MaxTextLength, ScanLimit.TextTooLong, DisplayName = "in text too long")]
    public void ACanaryFoundByAScanThatCouldNotFinishIsRefusedAsASecret(double budgetsPerReading, int padding, ScanLimit limit)
    {
        var canary = Canary("unfinished");
        var scanner = new SecretScanner(CanarySet.FromValues([canary]), new SteppingTimeProvider(SecretScanner.TimeBudget * budgetsPerReading));

        var scan = scanner.Scan($"use {canary} {new string('a', padding)}");

        Assert.AreEqual(limit, scan.Incomplete);
        Assert.AreEqual(Refusal.SecretFound, Refusal.CodeFor(scan));
    }

    public static IEnumerable<object[]> SecretsInJsonScansThatCouldNotFinish =>
    [
        ["a password value, on a clock out of time", "adminPassword", Password("unfinished"), 2.0, 0, ScanLimit.OutOfTime],
        ["a GitHub token beside a string too long", "build", "ghp_" + Chars(Alphanumeric, 36, "unfinished"), 0.0, SecretScanner.MaxTextLength, ScanLimit.TextTooLong],
        ["a canary beside a string too long", "note", Canary("unfinished"), 0.0, SecretScanner.MaxTextLength, ScanLimit.TextTooLong],
    ];

    [TestMethod]
    [DynamicData(nameof(SecretsInJsonScansThatCouldNotFinish))]
    public void ASecretFoundByAJsonScanThatCouldNotFinishIsRefusedAsASecret(string label, string name, string value, double budgetsPerReading, int padding, ScanLimit limit)
    {
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("unfinished")]), new SteppingTimeProvider(SecretScanner.TimeBudget * budgetsPerReading));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, string> { [name] = value, ["notes"] = new string('a', padding) }));

        var scan = scanner.ScanJson(json.RootElement);

        Assert.AreEqual(limit, scan.Incomplete, label);
        Assert.AreEqual(Refusal.SecretFound, Refusal.CodeFor(scan), label);
    }

    [TestMethod]
    public void AJsonScanIsIncompleteWhenTheRawTextOrAnyStringIsAndTooLongWins()
    {
        using var small = JsonDocument.Parse("""{ "name": "stbilling01", "sku": "Standard_LRS" }""");
        using var large = JsonDocument.Parse(JsonSerializer.Serialize(new { name = "stbilling01", notes = new string('a', SecretScanner.MaxTextLength + 1) }));
        var scanner = new SecretScanner(CanarySet.None, new FakeTimeProvider());

        Assert.IsNull(scanner.ScanJson(small.RootElement).Incomplete);
        Assert.AreEqual(ScanLimit.TextTooLong, scanner.ScanJson(large.RootElement).Incomplete);
        Assert.AreEqual(ScanLimit.OutOfTime, StoppedScanners.OutOfTime().ScanJson(small.RootElement).Incomplete);
        Assert.AreEqual(ScanLimit.TextTooLong, StoppedScanners.OutOfTime().ScanJson(large.RootElement).Incomplete);
        Assert.IsTrue(StoppedScanners.OutOfTime().ScanJson(small.RootElement).Found);
    }

    // A result built with a limit and no hit still refuses: Found is what every caller reads first.
    [TestMethod]
    public void AnIncompleteResultIsFoundEvenWithoutAHit()
    {
        Assert.IsTrue(new SecretScan([]) { Incomplete = ScanLimit.OutOfTime }.Found);
        Assert.IsTrue(new JsonSecretScan([]) { Incomplete = ScanLimit.TextTooLong }.Found);
    }
}
