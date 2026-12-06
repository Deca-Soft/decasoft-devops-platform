using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

[TestClass]
public sealed class SecretDetectorTests
{
    private const string Begin = "-----BEGIN ";
    private const string End = "-----END ";

    public static IEnumerable<object[]> Secrets =>
    [
        ["rsa private key", "config:\n", Begin + "RSA PRIVATE KEY-----\n" + Chars(Base64, 64, "rsa1") + "\n" + Chars(Base64, 20, "rsa2") + "\n" + End + "RSA PRIVATE KEY-----", "\nnext line", SecretKind.PrivateKey],
        ["openssh private key", "", Begin + "OPENSSH PRIVATE KEY-----\n" + Chars(Base64, 70, "ssh") + "\n" + End + "OPENSSH PRIVATE KEY-----", "", SecretKind.PrivateKey],
        ["private key cut off before its end line", "key: ", Begin + "PRIVATE KEY-----\n" + Chars(Base64, 64, "cut"), "", SecretKind.PrivateKey],
        ["jwt", "Authorization: Bearer ", "eyJ" + Chars(Base64Url, 30, "jwt1") + ".eyJ" + Chars(Base64Url, 60, "jwt2") + "." + Chars(Base64Url, 43, "jwt3"), " sent", SecretKind.Jwt],
        ["unsigned jwt", "token ", "eyJ" + Chars(Base64Url, 20, "jwt4") + ".eyJ" + Chars(Base64Url, 40, "jwt5") + ".", " here", SecretKind.Jwt],
        ["sql password", "Server=tcp:fake.invalid,1433;Database=db;User ID=app;Password=", "Fk" + Chars(Alphanumeric, 14, "sql") + "!", ";Encrypt=True", SecretKind.ConnectionStringSecret],
        ["quoted sql password", "Server=fake.invalid;Pwd=\"", "two words " + Chars(Alphanumeric, 8, "quoted"), "\";", SecretKind.ConnectionStringSecret],
        ["storage account key", "DefaultEndpointsProtocol=https;AccountName=stfake;AccountKey=", Chars(Base64, 86, "account") + "==", ";EndpointSuffix=core.windows.net", SecretKind.ConnectionStringSecret],
        ["service bus shared access key", "Endpoint=sb://fake.invalid/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=", Chars(Base64, 43, "bus") + "=", "", SecretKind.ConnectionStringSecret],
        ["sas signature", "https://stfake.blob.core.windows.net/c/b.txt?sv=2024-11-04&sr=b&sp=r&sig=", Chars(Base64, 40, "sas") + "%3D", "", SecretKind.SasSignature],
        ["entra client secret", "value ", Chars(Alphanumeric, 3, "entra1") + "8Q~" + Chars(EntraSecretAlphabet, 34, "entra2"), " end", SecretKind.EntraClientSecret],
        ["azure devops pat", "pat ", Chars(Alphanumeric, 76, "ado1") + "AZDO" + Chars(Alphanumeric, 4, "ado2"), " end", SecretKind.AzureDevOpsPat],
        ["legacy azure devops pat", "pat ", Chars(LowerBase32, 52, "ado3"), " end", SecretKind.AzureDevOpsPat],
        ["github classic pat", "use ", "ghp_" + Chars(Alphanumeric, 36, "gh1"), " now", SecretKind.GitHubToken],
        ["github app token", "", "ghs_" + Chars(Alphanumeric, 36, "gh2"), "", SecretKind.GitHubToken],
        ["github fine-grained pat", "token ", "github_pat_" + Chars(Alphanumeric, 22, "gh3") + "_" + Chars(Alphanumeric, 59, "gh4"), "", SecretKind.GitHubToken],
        ["anthropic key", "key ", "sk-ant-" + "api03-" + Chars(Base64Url, 80, "ant"), " end", SecretKind.AnthropicKey],
        ["aws access key id", "id ", "AKIA" + Chars(UpperBase32, 16, "aws1"), " end", SecretKind.AwsKey],
        ["aws secret access key", "aws_secret_access_key = ", Chars(Base64, 40, "aws2"), "", SecretKind.AwsKey],
        ["client secret after its keyword", "client_secret: ", Chars(Alphanumeric, 30, "kw1") + "7", "", SecretKind.KeywordToken],
        ["json api key", "{\"apiKey\": \"", Chars(Alphanumeric, 39, "kw2") + "4", "\"}", SecretKind.KeywordToken],
        ["environment password", "DB_PASSWORD=", Chars(Alphanumeric, 19, "kw3") + "2", "", SecretKind.KeywordToken],
    ];

    public static IEnumerable<object[]> NearMisses =>
    [
        ["inventory text", "Storage account stfake01 in rg-billing-test (westeurope), tags: owner=team-billing, costCenter=4711."],
        ["resource id", "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-billing-test/providers/Microsoft.Storage/storageAccounts/stfake01"],
        ["guid", "Subscription 3f2b8c1e-4d5a-4b6c-9e7f-0a1b2c3d4e5f was scanned."],
        ["public key block", Begin + "PUBLIC KEY-----\n" + Chars(Base64, 64, "pub") + "\n" + End + "PUBLIC KEY-----"],
        ["certificate block", Begin + "CERTIFICATE-----\n" + Chars(Base64, 64, "cert") + "\n" + End + "CERTIFICATE-----"],
        ["jwt header alone", "eyJ" + Chars(Base64Url, 30, "head")],
        ["jwt-like with a second segment that is not json", "eyJ" + Chars(Base64Url, 20, "j1") + ".abc" + Chars(Base64Url, 20, "j2") + "." + Chars(Base64Url, 20, "j3")],
        ["empty password", "Server=fake.invalid;User ID=app;Password=;Encrypt=True"],
        ["placeholder password in braces", "Server=fake.invalid;Password={your-password};"],
        ["placeholder password in angle brackets", "Server=fake.invalid;Password=<password>;"],
        ["password from a pipeline variable", "Server=fake.invalid;Password=$(DbPassword);"],
        ["masked password", "Server=fake.invalid;Password=*****;"],
        ["shared access key name without a key", "Endpoint=sb://fake.invalid/;SharedAccessKeyName=RootManageSharedAccessKey;EntityPath=orders"],
        ["integrated security", "Server=fake.invalid;Database=db;Integrated Security=true;"],
        ["short sig", "https://fake.invalid/b?sv=1&sig=abc"],
        ["signature parameter", "https://fake.invalid/b?signature=" + Chars(Alphanumeric, 20, "sigword") + "&x=1"],
        ["entra shape without the tilde", Chars(Alphanumeric, 3, "e1") + "8Q-" + Chars(Alphanumeric, 34, "e2")],
        ["entra shape too short", Chars(Alphanumeric, 3, "e3") + "8Q~" + Chars(Alphanumeric, 20, "e4")],
        ["azdo at the wrong place", Chars(Alphanumeric, 75, "a1") + "AZDO" + Chars(Alphanumeric, 4, "a2")],
        ["base32 run with a character outside base32", Chars(LowerBase32, 51, "b1") + "1"],
        ["github token one short", "ghp_" + Chars(Alphanumeric, 35, "g1")],
        ["github unknown prefix", "ghx_" + Chars(Alphanumeric, 36, "g2")],
        ["anthropic prefix in prose", "Anthropic keys start with sk-ant- and are shown once."],
        ["anthropic prefix too short", "sk-ant-api03"],
        ["aws key id one short", "AKIA" + Chars(UpperBase32, 15, "w1")],
        ["aws key id in lower case", "akia" + Chars(LowerBase32, 16, "w2")],
        ["password placeholder", "password = changeme"],
        ["keyword with a low-entropy value", "token: aaaaaaaaaaaaaaaaaaaa1"],
        ["keyword with a value without digits", "token: abcdefghijklmnopqrstuvwx"],
        ["secret name", "secretName: kv-billing-secret-2024abc"],
        ["token url", "tokenUrl: https://login.invalid/oauth2/v2.0/token"],
    ];

    [TestMethod]
    [DynamicData(nameof(Secrets))]
    public void EachDetectorFindsItsSecretWhereItIs(string label, string before, string secret, string after, SecretKind kind)
    {
        var scan = Scanner().Scan(before + secret + after);

        Assert.Contains(new SecretHit(kind, before.Length, secret.Length), scan.Hits, label);
        Assert.IsFalse(scan.CanaryFound, label);
    }

    [TestMethod]
    [DynamicData(nameof(NearMisses))]
    public void NearMissesAreNotSecrets(string label, string text)
    {
        var scan = Scanner().Scan(text);

        Assert.IsEmpty(scan.Hits, $"{label}: {string.Join(", ", scan.Hits)}");
    }

    [TestMethod]
    public void TextWithoutSecretsHasNoHits()
    {
        Assert.IsFalse(Scanner().Scan(string.Empty).Found);
        Assert.IsFalse(Scanner().Scan("Create a storage account in rg-billing-test, tier Standard_LRS.").Found);
    }

    [TestMethod]
    public void AZeroWidthCharacterInsideATokenDoesNotHideIt()
    {
        var token = "gh\u200Bp_" + Chars(Alphanumeric, 36, "zw");

        var scan = Scanner().Scan("use " + token);

        Assert.Contains(new SecretHit(SecretKind.GitHubToken, 4, token.Length), scan.Hits);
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
    public void TextLongerThanTheLimitIsAHitOverTheWholeText()
    {
        var text = new string('a', SecretScanner.MaxTextLength + 1);

        var scan = Scanner().Scan(text);

        Assert.AreEqual(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length), Assert.ContainsSingle(scan.Hits));
    }

    [TestMethod]
    public void AScanThatRunsOutOfTimeIsAHitOverTheWholeText()
    {
        const string Text = "Nothing secret here, only a slow clock.";
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("slow")]), new SteppingTimeProvider(SecretScanner.TimeBudget / 2));

        var scan = scanner.Scan(Text);

        Assert.Contains(new SecretHit(SecretKind.ScanIncomplete, 0, Text.Length), scan.Hits);
        Assert.IsTrue(scan.Found);
    }

    [TestMethod]
    public void AScanWithinItsTimeBudgetIsNotAHit()
    {
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("still")]), new FakeTimeProvider());

        Assert.IsFalse(scanner.Scan("Nothing secret here.").Found);
    }

    [TestMethod]
    public void NullTextIsRefused()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => Scanner().Scan(null!));
    }

    private static SecretScanner Scanner() => new(CanarySet.None, new FakeTimeProvider());

    /// <summary>Every reading of the clock moves it on, as a slow scan would.</summary>
    private sealed class SteppingTimeProvider(TimeSpan step) : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Add(ref _ticks, step.Ticks);
    }
}
