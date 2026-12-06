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
    public void ACanaryTheScanCouldNotMatchIsRefusedWithoutItsValueInTheMessage(string canary)
    {
        var error = Assert.ThrowsExactly<ArgumentException>(() => CanarySet.FromValues([canary]));

        Assert.DoesNotContain(canary, error.Message);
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
