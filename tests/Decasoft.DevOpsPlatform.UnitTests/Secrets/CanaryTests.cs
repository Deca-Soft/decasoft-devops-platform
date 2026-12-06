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
        var text = "password token key secret note " + canary;
        var scanner = new SecretScanner(CanarySet.FromValues([canary]), new SteppingTimeProvider(SecretScanner.TimeBudget / 2));

        var scan = scanner.Scan(text);

        Assert.Contains(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length), scan.Hits);
        Assert.Contains(new SecretHit(SecretKind.Canary, text.Length - canary.Length, canary.Length), scan.Hits);
        Assert.IsTrue(scan.CanaryFound);
        Assert.IsTrue(scan.CanaryNotRuledOut);
    }

    [TestMethod]
    public void ATextTooLongForTheCanarySearchLeavesTheCanaryNotRuledOut()
    {
        var text = new string('a', SecretScanner.MaxCanarySearchLength + 1);

        var scan = Scanner(Canary("huge")).Scan(text);

        Assert.Contains(new SecretHit(SecretKind.CanarySearchIncomplete, 0, text.Length), scan.Hits);
        Assert.IsFalse(scan.CanaryFound);
        Assert.IsTrue(scan.CanaryNotRuledOut);
    }

    [TestMethod]
    public void TheCanarySearchIgnoresTheTimeBudget()
    {
        var canary = Canary("clock");
        var text = string.Concat(Enumerable.Repeat("{\"name\":\"vm-01\",\"tags\":{\"owner\":\"team\"}},", 4_000)) + canary;
        var scanner = new SecretScanner(CanarySet.FromValues([canary]), new SteppingTimeProvider(SecretScanner.TimeBudget * 2));

        var scan = scanner.Scan(text);

        Assert.IsTrue(scan.CanaryFound);
        Assert.DoesNotContain(SecretKind.CanarySearchIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    public static IEnumerable<object[]> CanaryForms =>
    [
        ["lower case", (Func<string, string>)(canary => canary.ToLowerInvariant())],
        ["upper case", (Func<string, string>)(canary => canary.ToUpperInvariant())],
        ["reversed", (Func<string, string>)(canary => new string([.. canary.Reverse()]))],
        ["hex", (Func<string, string>)(canary => Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(canary)))],
        ["lower-case hex", (Func<string, string>)(canary => Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(canary)).ToLowerInvariant())],
        ["base64", (Func<string, string>)(canary => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(canary)))],
        ["base64 after one byte", (Func<string, string>)(canary => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("x" + canary)))],
        ["base64 after two bytes", (Func<string, string>)(canary => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("xy" + canary)))],
        ["url-safe base64 after one byte", (Func<string, string>)(canary => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("?" + canary)).Replace('+', '-').Replace('/', '_'))],
        ["spaced out", (Func<string, string>)(canary => string.Join(' ', canary.ToCharArray()))],
        ["split over lines", (Func<string, string>)(canary => canary[..10] + "\n" + canary[10..20] + "\r\n" + canary[20..])],
        ["separators changed", (Func<string, string>)(canary => canary.Replace('-', '_') + "")],
        ["dotted", (Func<string, string>)(canary => string.Join('.', canary.Chunk(4).Select(chunk => new string(chunk))))],
        ["mixed case without separators", (Func<string, string>)(canary => canary.Replace("-", string.Empty, StringComparison.Ordinal).ToUpperInvariant())],
        ["base32", (Func<string, string>)(canary => FakeSecrets.Base32Of(canary))],
        ["lower-case base32", (Func<string, string>)(canary => FakeSecrets.Base32Of(canary).ToLowerInvariant())],
        ["base32 after one byte", (Func<string, string>)(canary => FakeSecrets.Base32Of("x" + canary))],
        ["base32 after two bytes", (Func<string, string>)(canary => FakeSecrets.Base32Of("xy" + canary))],
        ["base32 after three bytes", (Func<string, string>)(canary => FakeSecrets.Base32Of("xyz" + canary))],
        ["base32 after four bytes", (Func<string, string>)(canary => FakeSecrets.Base32Of("wxyz" + canary))],
        ["utf-16 base64", (Func<string, string>)(canary => FakeSecrets.Utf16Base64Of(canary))],
        ["utf-16 base64 after one character", (Func<string, string>)(canary => FakeSecrets.Utf16Base64Of("x" + canary))],
        ["utf-16 base64 after two characters", (Func<string, string>)(canary => FakeSecrets.Utf16Base64Of("xy" + canary))],
        ["decimal character codes", (Func<string, string>)(canary => "[" + string.Join(", ", canary.Select(character => ((int)character).ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]")],
        ["hexadecimal character codes", (Func<string, string>)(canary => string.Join(",", canary.Select(character => "0x" + ((int)character).ToString("x2", System.Globalization.CultureInfo.InvariantCulture))))],
        ["esc 7 inside", (Func<string, string>)(canary => canary[..10] + "\u001B7" + canary[10..])],
        ["esc ( B inside", (Func<string, string>)(canary => canary[..10] + "\u001B(B" + canary[10..])],
        ["tput sgr0 inside", (Func<string, string>)(canary => canary[..10] + "\u001B(B\u001B[m" + canary[10..])],
        ["decimal character codes over lines", (Func<string, string>)(canary => string.Join(",\n", canary.Chunk(6).Select(chunk => string.Join(", ", chunk.Select(character => ((int)character).ToString(System.Globalization.CultureInfo.InvariantCulture))))))],
        ["decimal character codes separated by spaces", (Func<string, string>)(canary => string.Join(" ", canary.Select(character => ((int)character).ToString(System.Globalization.CultureInfo.InvariantCulture))))],
        ["octal escapes", (Func<string, string>)(canary => string.Concat(canary.Select(character => "\\" + Convert.ToString(character, 8))))],
        ["decimal character codes one per line", (Func<string, string>)(canary => string.Join("\n", canary.Select(character => ((int)character).ToString(System.Globalization.CultureInfo.InvariantCulture))))],
        ["hexadecimal character codes one per line", (Func<string, string>)(canary => string.Join("\n", canary.Select(character => "0x" + ((int)character).ToString("x2", System.Globalization.CultureInfo.InvariantCulture))))],
    ];

    [TestMethod]
    [DynamicData(nameof(CanaryForms))]
    public void ACanaryCopiedOutInAnotherFormIsStillACanary(string label, Func<string, string> transform)
    {
        var canary = Canary("forms");
        var form = transform(canary);
        const string Before = "note: ";

        var scan = Scanner(canary).Scan(Before + form + " end");

        // A base64 form is found by the characters only the canary's bytes decide, so the hit may stop short of the padding.
        Assert.IsTrue(
            scan.Hits.Any(hit => hit.Kind == SecretKind.Canary && hit.Start >= Before.Length && hit.Start + hit.Length <= Before.Length + form.Length),
            $"{label}: {string.Join(", ", scan.Hits)}");
    }

    [TestMethod]
    public void ACompleteScanWithoutTheCanaryRulesItOut()
    {
        var scan = Scanner(Canary("ruled")).Scan("ghp_" + Chars(Alphanumeric, 36, "ruled"));

        Assert.IsTrue(scan.Found);
        Assert.IsFalse(scan.CanaryNotRuledOut);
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
