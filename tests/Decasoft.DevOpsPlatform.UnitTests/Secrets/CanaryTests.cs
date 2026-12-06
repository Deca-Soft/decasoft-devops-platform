using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

[TestClass]
public sealed class CanaryTests
{
    [TestMethod]
    public void ACanaryIsReportedAsACanaryWhereItIs()
    {
        var canary = Canary("one");
        const string Before = "Tag note: ";

        var scan = Scanner(canary).Scan(Before + canary + " end");

        Assert.Contains(new SecretHit(SecretKind.Canary, Before.Length, canary.Length), scan.Hits);
        Assert.IsTrue(scan.CanaryFound);
    }

    [TestMethod]
    public void AnotherSecretIsNotReportedAsACanary()
    {
        var scan = Scanner(Canary("two")).Scan("ghp_" + Chars(Alphanumeric, 36, "notcanary"));

        Assert.IsTrue(scan.Found);
        Assert.IsFalse(scan.CanaryFound);
        Assert.DoesNotContain(SecretKind.Canary, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    [TestMethod]
    public void ACanaryAndAnotherSecretInOneTextAreBothReported()
    {
        var canary = Canary("both");
        var token = "ghp_" + Chars(Alphanumeric, 36, "both");
        var text = canary + " and " + token;

        var scan = Scanner(canary).Scan(text);

        Assert.Contains(new SecretHit(SecretKind.Canary, 0, canary.Length), scan.Hits);
        Assert.Contains(new SecretHit(SecretKind.GitHubToken, canary.Length + 5, token.Length), scan.Hits);
    }

    [TestMethod]
    public void ACanaryInsideALongerWordIsFound()
    {
        var canary = Canary("inside");

        var scan = Scanner(canary).Scan("prefix" + canary + "suffix");

        Assert.Contains(new SecretHit(SecretKind.Canary, 6, canary.Length), scan.Hits);
    }

    [TestMethod]
    public void ACanarySplitByAZeroWidthCharacterIsFoundOverItsOriginalPlace()
    {
        var canary = Canary("split");
        var split = canary[..8] + "\u200B" + canary[8..];

        var scan = Scanner(canary).Scan("x " + split);

        Assert.Contains(new SecretHit(SecretKind.Canary, 2, split.Length), scan.Hits);
    }

    [TestMethod]
    public void EachConfiguredCanaryIsFound()
    {
        var first = Canary("first");
        var second = Canary("second") + "-longer";
        var scanner = new SecretScanner(CanarySet.FromValues([first, second]), new FakeTimeProvider());

        Assert.IsTrue(scanner.Scan(first).CanaryFound);
        Assert.IsTrue(scanner.Scan(second).CanaryFound);
    }

    [TestMethod]
    public void ACanaryWithOneCharacterChangedIsNotACanary()
    {
        var canary = Canary("changed");
        var changed = canary[..^1] + (canary[^1] == 'x' ? 'y' : 'x');

        var scan = Scanner(canary).Scan(changed);

        Assert.IsFalse(scan.CanaryFound);
    }

    [TestMethod]
    public void ACanaryCutShortIsNotACanary()
    {
        var canary = Canary("cut");

        Assert.IsFalse(Scanner(canary).Scan(canary[..^1]).CanaryFound);
    }

    [TestMethod]
    public void NoCanariesFindsNoCanary()
    {
        var scan = new SecretScanner(CanarySet.None, new FakeTimeProvider()).Scan(Canary("none"));

        Assert.IsFalse(scan.CanaryFound);
    }

    [TestMethod]
    [DataRow("short-canary")]
    [DataRow("canary with spaces in it")]
    [DataRow("canary-with-zero\u200Bwidth-space")]
    [DataRow("canary-with-full-width-\uFF41")]
    [DataRow("canary-with-an-accent-\u00E9")]
    [DataRow("canary-with-a-cyrillic-\u0430")]
    public void ACanaryTheScanCouldNotMatchIsRefusedWithoutItsValueInTheMessage(string canary)
    {
        var error = Assert.ThrowsExactly<ArgumentException>(() => CanarySet.FromValues([canary]));

        Assert.DoesNotContain(canary, error.Message);
    }

    [TestMethod]
    public void ACanaryLongerThanTheLimitIsRefused()
    {
        var canary = Chars(Alphanumeric, CanarySet.MaximumLength + 1, "long");

        var error = Assert.ThrowsExactly<ArgumentException>(() => CanarySet.FromValues([canary]));

        Assert.DoesNotContain(canary, error.Message);
    }

    [TestMethod]
    public void MoreDistinctCanaryLengthsThanTheLimitAreRefused()
    {
        var canaries = Enumerable.Range(0, CanarySet.MaximumDistinctLengths + 1)
            .Select(index => Chars(Alphanumeric, CanarySet.MinimumLength + index, "lengths" + index))
            .ToList();

        Assert.ThrowsExactly<ArgumentException>(() => CanarySet.FromValues(canaries));
        Assert.IsNotNull(CanarySet.FromValues(canaries.Take(CanarySet.MaximumDistinctLengths)));
    }

    [TestMethod]
    public void ACanaryPastTheLengthLimitIsStillFound()
    {
        var canary = Canary("past");
        var before = new string('a', SecretScanner.MaxTextLength) + " ";
        var text = before + canary;

        var scan = Scanner(canary).Scan(text);

        Assert.Contains(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length), scan.Hits);
        Assert.Contains(new SecretHit(SecretKind.Canary, before.Length, canary.Length), scan.Hits);
        Assert.IsTrue(scan.CanaryFound);
    }

    [TestMethod]
    public void ACanaryIsStillFoundWhenTheOtherDetectorsRunOutOfTime()
    {
        var canary = Canary("budget");
        var text = "note " + canary;
        var scanner = new SecretScanner(CanarySet.FromValues([canary]), new SteppingTimeProvider(SecretScanner.TimeBudget / 2));

        var scan = scanner.Scan(text);

        Assert.Contains(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length), scan.Hits);
        Assert.Contains(new SecretHit(SecretKind.Canary, 5, canary.Length), scan.Hits);
        Assert.IsTrue(scan.CanaryFound);
        Assert.IsTrue(scan.CanaryNotRuledOut);
    }

    [TestMethod]
    public void ACanarySearchThatRunsOutOfTimeLeavesTheCanaryNotRuledOut()
    {
        var text = string.Concat(Enumerable.Repeat("{\"name\":\"vm-01\",\"tags\":{\"owner\":\"team\"}},", 4_000));
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("slow")]), new SteppingTimeProvider(SecretScanner.TimeBudget / 2));

        var scan = scanner.Scan(text);

        Assert.Contains(new SecretHit(SecretKind.CanarySearchIncomplete, 0, text.Length), scan.Hits);
        Assert.IsFalse(scan.CanaryFound);
        Assert.IsTrue(scan.CanaryNotRuledOut);
    }

    [TestMethod]
    public void ACompleteScanWithoutTheCanaryRulesItOut()
    {
        var scan = Scanner(Canary("ruled")).Scan("ghp_" + Chars(Alphanumeric, 36, "ruled"));

        Assert.IsTrue(scan.Found);
        Assert.IsFalse(scan.CanaryNotRuledOut);
    }

    // Timed: other tests running beside it would measure the machine, not the scan.
    [TestMethod]
    [DoNotParallelize]
    public void SixteenCanaryLengthsOverSixtyFourKilobytesOfJsonFinishWellUnderTheBudget()
    {
        var canaries = Enumerable.Range(0, CanarySet.MaximumDistinctLengths)
            .Select(index => Chars(Alphanumeric, CanarySet.MinimumLength + index, "speed" + index))
            .ToList();
        var row = "{\"id\":\"/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-billing/providers/Microsoft.Compute/virtualMachines/vm-01\",\"tags\":{\"owner\":\"team-billing\"}},";
        var json = "[" + string.Concat(Enumerable.Repeat(row, (64 * 1024 / row.Length) + 1)) + "]";
        var scanner = new SecretScanner(CanarySet.FromValues(canaries), TimeProvider.System);
        scanner.Scan(json);

        var started = TimeProvider.System.GetTimestamp();
        var scan = scanner.Scan(json);
        var elapsed = TimeProvider.System.GetElapsedTime(started);

        Assert.IsEmpty(scan.Hits);
        Assert.IsLessThan(SecretScanner.TimeBudget / 2, elapsed, $"took {elapsed.TotalMilliseconds} ms");
    }

    [TestMethod]
    public void TheSetHoldsNoCanaryInPlainText()
    {
        var canary = Canary("plain");
        var set = CanarySet.FromValues([canary]);

        var fields = typeof(CanarySet).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        Assert.IsNotEmpty(fields);
        foreach (var field in fields)
        {
            Assert.AreNotEqual(typeof(string), field.FieldType, field.Name);
            Assert.AreNotEqual(typeof(char[]), field.FieldType, field.Name);
        }

        Assert.DoesNotContain(canary, set.ToString() ?? string.Empty);
    }

    private static SecretScanner Scanner(string canary) => new(CanarySet.FromValues([canary]), new FakeTimeProvider());
}
