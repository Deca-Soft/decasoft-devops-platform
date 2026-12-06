using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

[TestClass]
public sealed class HiddenTextTests
{
    [TestMethod]
    [DataRow("zero width space", "\u200B")]
    [DataRow("zero width joiner", "\u200D")]
    [DataRow("word joiner", "\u2060")]
    [DataRow("byte order mark", "\uFEFF")]
    [DataRow("soft hyphen", "\u00AD")]
    [DataRow("right-to-left override", "\u202E")]
    [DataRow("left-to-right isolate", "\u2066")]
    [DataRow("arabic letter mark", "\u061C")]
    [DataRow("combining grapheme joiner", "\u034F")]
    [DataRow("hangul choseong filler", "\u115F")]
    [DataRow("hangul jungseong filler", "\u1160")]
    [DataRow("khmer inherent vowel", "\u17B4")]
    [DataRow("mongolian variation selector", "\u180B")]
    [DataRow("mongolian vowel separator", "\u180E")]
    [DataRow("hangul filler", "\u3164")]
    [DataRow("variation selector", "\uFE0F")]
    [DataRow("halfwidth hangul filler", "\uFFA0")]
    [DataRow("tag character", "\uDB40\uDC01")]
    [DataRow("variation selector supplement", "\uDB40\uDD00")]
    [DataRow("null", "\u0000")]
    [DataRow("delete", "\u007F")]
    [DataRow("c1 control", "\u0090")]
    [DataRow("escape sequence", "\u001B[31m")]
    [DataRow("operating system command", "\u001B]0;title\u0007")]
    public void AnInvisibleCharacterInsideATokenDoesNotHideIt(string label, string invisible)
    {
        var token = "gh" + invisible + "p_" + Chars(Alphanumeric, 36, "hidden");

        var scan = Scanner().Scan("use " + token);

        Assert.Contains(new SecretHit(SecretKind.GitHubToken, 4, token.Length), scan.Hits, label);
    }

    [TestMethod]
    [DataRow("zero width space", "\u200B")]
    [DataRow("combining grapheme joiner", "\u034F")]
    [DataRow("hangul filler", "\u3164")]
    [DataRow("variation selector", "\uFE0F")]
    [DataRow("halfwidth hangul filler", "\uFFA0")]
    [DataRow("tag character", "\uDB40\uDC01")]
    [DataRow("null", "\u0000")]
    [DataRow("escape sequence", "\u001B[0m")]
    public void AnInvisibleCharacterInsideACanaryDoesNotHideIt(string label, string invisible)
    {
        var canary = Canary("hidden");
        var split = canary[..9] + invisible + canary[9..];

        var scan = Scanner(canary).Scan("x " + split);

        Assert.Contains(new SecretHit(SecretKind.Canary, 2, split.Length), scan.Hits, label);
    }

    [TestMethod]
    public void FullWidthLettersDoNotHideAToken()
    {
        var token = "\uFF53\uFF4B\uFF0D\uFF41\uFF4E\uFF54\uFF0D" + Chars(Base64Url, 40, "wide");

        var scan = Scanner().Scan(token);

        Assert.Contains(new SecretHit(SecretKind.AnthropicKey, 0, token.Length), scan.Hits);
    }

    [TestMethod]
    public void ABidiControlInsideAConnectionStringDoesNotHideThePassword()
    {
        const string Before = "Server=fake.invalid;Pass\u202Eword=";
        var password = "Fk" + Chars(Alphanumeric, 14, "bidi");

        var scan = Scanner().Scan(Before + password + ";");

        Assert.Contains(new SecretHit(SecretKind.ConnectionStringSecret, Before.Length, password.Length), scan.Hits);
    }

    [TestMethod]
    [DataRow("cyrillic er in ghp_", "gh\u0440_", SecretKind.GitHubToken)]
    [DataRow("greek omicron and rho in gho_", "gh\u03BF_", SecretKind.GitHubToken)]
    [DataRow("cyrillic dze and a in sk-ant-", "\u0455k-\u0430nt-", SecretKind.AnthropicKey)]
    [DataRow("cyrillic ka and a in sk-ant-", "s\u043A-\u0430nt-", SecretKind.AnthropicKey)]
    [DataRow("greek kappa in sk-ant-", "s\u03BA-ant-", SecretKind.AnthropicKey)]
    [DataRow("latin kra in sk-ant-", "s\u0138-ant-", SecretKind.AnthropicKey)]
    [DataRow("non-breaking hyphens in sk-ant-", "sk\u2011ant\u2011", SecretKind.AnthropicKey)]
    [DataRow("hyphens in sk-ant-", "sk\u2010ant\u2010", SecretKind.AnthropicKey)]
    [DataRow("full-width underscore in ghp_", "ghp\uFF3F", SecretKind.GitHubToken)]
    public void ALookAlikeLetterInAKnownPrefixDoesNotHideTheToken(string label, string prefix, SecretKind kind)
    {
        var token = prefix + Chars(Alphanumeric, 40, "prefix");

        var scan = Scanner().Scan(token + " end");

        Assert.Contains(new SecretHit(kind, 0, token.Length), scan.Hits, label);
    }

    [TestMethod]
    public void CyrillicAndGreekCapitalsInAnAwsKeyIdDoNotHideIt()
    {
        var key = "\u0410\u039A\u0406\u0391" + Chars(UpperBase32, 16, "homoglyph");

        var scan = Scanner().Scan("id " + key);

        Assert.Contains(new SecretHit(SecretKind.AwsAccessKeyId, 3, key.Length), scan.Hits);
    }

    [TestMethod]
    public void ACanaryWrittenWithLookAlikeLettersIsFound()
    {
        var canary = Canary("lookalike");
        var disguised = "\u0441\u0430nary" + canary["canary".Length..];

        var scan = Scanner(canary).Scan(disguised);

        Assert.Contains(new SecretHit(SecretKind.Canary, 0, disguised.Length), scan.Hits);
    }

    [TestMethod]
    public void AnExpandingCompatibilityCharacterKeepsTheOffsetsOfTheOriginalText()
    {
        const string Before = "\uFB01le \u2460 ";
        var token = "ghp_" + Chars(Alphanumeric, 36, "ligature");

        var scan = Scanner().Scan(Before + token);

        Assert.Contains(new SecretHit(SecretKind.GitHubToken, Before.Length, token.Length), scan.Hits);
    }

    private static SecretScanner Scanner() => new(CanarySet.None, new FakeTimeProvider());

    private static SecretScanner Scanner(string canary) => new(CanarySet.FromValues([canary]), new FakeTimeProvider());
}
