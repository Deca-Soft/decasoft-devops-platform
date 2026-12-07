using System.Text;
using System.Text.Json;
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
        ["private key in lower case", "", Begin.ToLowerInvariant() + "rsa private key-----\n" + Chars(Base64, 64, "lower") + "\n" + End.ToLowerInvariant() + "rsa private key-----", "", SecretKind.PrivateKey],
        ["private key header with double spaces", "", "-----BEGIN  RSA  PRIVATE KEY-----\n" + Chars(Base64, 64, "double") + "\n" + End + "RSA PRIVATE KEY-----", "", SecretKind.PrivateKey],
        ["putty key file", "file:\n", "PuTTY-User-Key-File-3: ssh-ed25519\nEncryption: none\nComment: fake\nPublic-Lines: 1\n" + Chars(Base64, 64, "pp1") + "\nPrivate-Lines: 1\n" + Chars(Base64, 44, "pp2") + "\nPrivate-MAC: " + Chars("0123456789abcdef", 64, "pp3"), "\n", SecretKind.PrivateKey],
        ["jwt", "Authorization: Bearer ", "eyJ" + Chars(Base64Url, 30, "jwt1") + ".eyJ" + Chars(Base64Url, 60, "jwt2") + "." + Chars(Base64Url, 43, "jwt3"), " sent", SecretKind.Jwt],
        ["unsigned jwt", "token ", "eyJ" + Chars(Base64Url, 20, "jwt4") + ".eyJ" + Chars(Base64Url, 40, "jwt5") + ".", " here", SecretKind.Jwt],
        ["sql password", "Server=tcp:fake.invalid,1433;Database=db;User ID=app;Password=", "Fk" + Chars(Alphanumeric, 14, "sql") + "!", ";Encrypt=True", SecretKind.ConnectionStringSecret],
        ["quoted sql password", "Server=fake.invalid;Pwd=\"", "two words " + Chars(Alphanumeric, 8, "quoted"), "\";", SecretKind.ConnectionStringSecret],
        ["odbc braced password with a semicolon", "Driver={ODBC Driver 18 for SQL Server};Server=fake.invalid;Pwd={", "Fk1;x}}" + Chars(Alphanumeric, 6, "odbc") + "!q", "};", SecretKind.ConnectionStringSecret],
        ["password starting with a dollar", "Server=fake.invalid;Password=", "$Fk9" + Chars(Alphanumeric, 8, "dollar"), ";", SecretKind.ConnectionStringSecret],
        ["password starting with a percent", "Server=fake.invalid;Password=", "%Fk9" + Chars(Alphanumeric, 8, "percent"), ";", SecretKind.ConnectionStringSecret],
        ["storage account key", "DefaultEndpointsProtocol=https;AccountName=stfake;AccountKey=", Chars(Base64, 86, "account") + "==", ";EndpointSuffix=core.windows.net", SecretKind.ConnectionStringSecret],
        ["service bus shared access key", "Endpoint=sb://fake.invalid/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=", Chars(Base64, 43, "bus") + "=", "", SecretKind.ConnectionStringSecret],
        ["sas signature", "https://stfake.blob.core.windows.net/c/b.txt?sv=2024-11-04&sr=b&sp=r&sig=", Chars(Base64, 40, "sas") + "%3D", "", SecretKind.SasSignature],
        ["entra client secret", "value ", Chars(Alphanumeric, 3, "entra1") + "8Q~" + Chars(EntraSecretAlphabet, 34, "entra2"), " end", SecretKind.EntraClientSecret],
        ["azure devops pat", "pat ", Chars(Alphanumeric, 76, "ado1") + "AZDO" + Chars(Alphanumeric, 4, "ado2"), " end", SecretKind.AzureDevOpsPat],
        ["legacy azure devops pat", "pat ", Chars(LowerBase32, 52, "ado3"), " end", SecretKind.AzureDevOpsLegacyPat],
        ["github classic pat", "use ", "ghp_" + Chars(Alphanumeric, 36, "gh1"), " now", SecretKind.GitHubToken],
        ["github app token", "", "ghs_" + Chars(Alphanumeric, 36, "gh2"), "", SecretKind.GitHubToken],
        ["github fine-grained pat", "token ", "github_pat_" + Chars(Alphanumeric, 22, "gh3") + "_" + Chars(Alphanumeric, 59, "gh4"), "", SecretKind.GitHubToken],
        ["anthropic key", "key ", "sk-ant-" + "api03-" + Chars(Base64Url, 80, "ant"), " end", SecretKind.AnthropicKey],
        ["aws access key id", "id ", "AKIA" + Chars(UpperBase32, 16, "aws1"), " end", SecretKind.AwsAccessKeyId],
        ["aws secret access key", "aws_secret_access_key = ", Chars(Base64, 40, "aws2"), "", SecretKind.AwsSecretAccessKey],
        ["client secret after its keyword", "client_secret: ", Chars(Alphanumeric, 30, "kw1") + "7", "", SecretKind.KeywordToken],
        ["json api key", "{\"apiKey\": \"", Chars(Alphanumeric, 39, "kw2") + "4", "\"}", SecretKind.KeywordToken],
        ["environment password", "DB_PASSWORD=", Chars(Alphanumeric, 19, "kw3") + "2", "", SecretKind.KeywordToken],
        ["environment password with symbols", "DB_PASSWORD=", Password("env"), "", SecretKind.KeywordToken],
        ["exported quoted token with a space", "export API_TOKEN='", Password("export") + " tail", "'", SecretKind.KeywordToken],
        ["json password a person chose", "{\"password\": \"", "Summer2024" + "!Secure", "\"}", SecretKind.KeywordToken],
        ["quoted client secret of symbols", "client_secret: \"", "Ab1!Cd2@" + "Ef3#Gh4$Ij5%", "\"", SecretKind.KeywordToken],
        ["quoted passphrase", "password: \"", "correct horse " + "battery 42 staple", "\"", SecretKind.KeywordToken],
        ["api key with a symbol inside", "api_key=", "Ab3dEf6h" + "!tail9Xy", "", SecretKind.KeywordToken],
        ["password without a connection string around it", "Password=", Password("bare"), "", SecretKind.KeywordToken],
        ["account key alone", "AccountKey=", Chars(Base64, 86, "alone") + "==", "", SecretKind.KeywordToken],
        ["primary key in json", "{\"primaryKey\": \"", Chars(Base64, 86, "primary") + "==", "\"}", SecretKind.KeywordToken],
        ["secondary key", "secondaryKey: ", Chars(Base64, 86, "secondary") + "==", "", SecretKind.KeywordToken],
        ["cosmos master key", "CosmosMasterKey=", Chars(Base64, 86, "master") + "==", "", SecretKind.KeywordToken],
        ["a name-like key holding a password", "passwordName: ", Password("steer"), "", SecretKind.KeywordToken],
        ["password stated in prose", "For the sa login the password is ", "Summer2024" + "!Secure", ".", SecretKind.KeywordToken],
        ["storage keys list", "[{\"keyName\": \"key1\", \"permissions\": \"FULL\", \"value\": \"", Chars(Base64, 86, "keys") + "==", "\"}]", SecretKind.AzureKey],
        ["key field with a strong value", "{\"key\": \"", Password("keyfield"), "\"}", SecretKind.KeyField],
        ["bearer authorization header", "Authorization: Bearer ", Chars(Base64Url, 32, "bearer"), "", SecretKind.AuthorizationHeader],
        ["basic authorization header", "Authorization: Basic ", BasicValue("service-account", "plain"), "", SecretKind.AuthorizationHeader],
        ["basic credentials outside a header", "curl -H 'Basic ", BasicValue("svc", Password("basic")), "' https://fake.invalid", SecretKind.BasicCredential],
        ["sqlcmd password", "sqlcmd -S fake.invalid -U sa -P ", Password("sqlcmd"), " -Q \"select 1\"", SecretKind.CommandLinePassword],
        ["mysql attached password", "mysql -u root -p", "Xk9#mP2" + Chars(Alphanumeric, 6, "mysql"), " db", SecretKind.CommandLinePassword],
        ["mysql password after a space", "mysqldump -u root -p ", Password("dump"), " db", SecretKind.CommandLinePassword],
    ];

    public static IEnumerable<object[]> NearMisses =>
    [
        ["inventory text", "Storage account stfake01 in rg-billing-test (westeurope), tags: owner=team-billing, costCenter=4711."],
        ["resource id", "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-billing-test/providers/Microsoft.Storage/storageAccounts/stfake01"],
        ["guid", "Subscription 3f2b8c1e-4d5a-4b6c-9e7f-0a1b2c3d4e5f was scanned."],
        ["tags as key and value", "[{\"key\":\"costCenter\",\"value\":\"4711\"},{\"key\":\"owner\",\"value\":\"team-billing\"}]"],
        ["public key block", Begin + "PUBLIC KEY-----\n" + Chars(Base64, 64, "pub") + "\n" + End + "PUBLIC KEY-----"],
        ["certificate block", Begin + "CERTIFICATE-----\n" + Chars(Base64, 64, "cert") + "\n" + End + "CERTIFICATE-----"],
        ["jwt header alone", "eyJ" + Chars(Base64Url, 30, "head")],
        ["jwt-like with a second segment that is not json", "eyJ" + Chars(Base64Url, 20, "j1") + ".abc" + Chars(Base64Url, 20, "j2") + "." + Chars(Base64Url, 20, "j3")],
        ["empty password", "Server=fake.invalid;User ID=app;Password=;Encrypt=True"],
        ["placeholder password in braces", "Server=fake.invalid;Password={your-password};"],
        ["placeholder password in angle brackets", "Server=fake.invalid;Password=<password>;"],
        ["password from a pipeline variable", "Server=fake.invalid;Password=$(DbPassword);"],
        ["password from a shell variable", "DB_PASSWORD=${DB_PASSWORD}"],
        ["password from a windows variable", "set PASSWORD=%DB_PASSWORD%"],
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
        ["password in a sentence", "Password reset email sent to the user."],
        ["secret in a sentence", "The secret is that nobody reads it."],
        ["bearer without a token", "Authorization: Bearer <token>"],
        ["basic in prose", "Basic auth is enabled on the endpoint."],
        ["mkdir with parents", "mkdir -p /tmp/build/output"],
        ["docker port", "docker run -p 8080:80 nginx"],
        ["scp port", "scp -P 22 file.txt host:/tmp"],
        ["url-encoded plain text", "rg%2Dbilling%2Dtest"],
    ];

    [TestMethod]
    [DynamicData(nameof(Secrets))]
    public void EachDetectorFindsItsSecretWhereItIs(string label, string before, string secret, string after, SecretKind kind)
    {
        var scan = Scanner().Scan(before + secret + after);

        Assert.IsTrue(scan.Hits.Any(hit => hit.Kind == kind && hit.Start <= before.Length && hit.Start + hit.Length >= before.Length + secret.Length), $"{label}: {string.Join(", ", scan.Hits)}");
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
    public void TextLongerThanTheLimitIsAHitOverTheWholeText()
    {
        var text = new string('a', SecretScanner.MaxTextLength + 1);

        var scan = Scanner().Scan(text);

        Assert.AreEqual(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length), Assert.ContainsSingle(scan.Hits));
    }

    [TestMethod]
    public void TheLimitFitsTheLargestAssistantMessage()
    {
        Assert.IsGreaterThanOrEqualTo(256 * 1024, SecretScanner.MaxTextLength);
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
    public void ARegexTimeoutWhileTheCopiesAreBuiltFailsClosedInsteadOfThrowing()
    {
        var text = string.Concat(Enumerable.Repeat("GET /search q=storage%20account&amp;page=2\n", 600));
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("regex")]), new TimingOutTimeProvider(answeredReadings: [1, 3]));

        var scan = scanner.Scan(text);

        Assert.Contains(new SecretHit(SecretKind.ScanIncomplete, 0, text.Length), scan.Hits);
        Assert.Contains(new SecretHit(SecretKind.CanarySearchIncomplete, 0, text.Length), scan.Hits);
    }

    // The readings the raw text takes are counted first, so the clock answers all of them and fails only the string's scan.
    [TestMethod]
    public void AJsonScanWhoseRawTextFinishedIsIncompleteWhenAStringInItRunsOutOfTime()
    {
        using var json = JsonDocument.Parse("""["password: x"]""");
        var counted = new CountingTimeProvider();
        new SecretScanner(CanarySet.None, counted).Scan(json.RootElement.GetRawText());
        var raw = counted.Readings;
        var scanner = new SecretScanner(CanarySet.None, new TimingOutTimeProvider(answeredReadings: [.. Enumerable.Range(1, raw + 1), raw + 3]));

        var scan = scanner.ScanJson(json.RootElement);

        Assert.DoesNotContain(new JsonSecretHit(JsonSecretHit.RawText, false, SecretKind.ScanIncomplete, 0, json.RootElement.GetRawText().Length), scan.Hits);
        Assert.Contains(new JsonSecretHit(0, false, SecretKind.ScanIncomplete, 0, "password: x".Length), scan.Hits);
        Assert.AreEqual(ScanLimit.OutOfTime, scan.Incomplete);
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

    private static string BasicValue(string user, string password) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password));

    private static SecretScanner Scanner() => new(CanarySet.None, new FakeTimeProvider());

    /// <summary>
    /// Throws what a pattern past its timeout throws, from every reading of the clock but the ones listed: the first reading
    /// of each attempt answers, the readings taken while its copies are built throw.
    /// </summary>
    private sealed class TimingOutTimeProvider(int[] answeredReadings) : TimeProvider
    {
        private int _readings;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() =>
            answeredReadings.Contains(Interlocked.Increment(ref _readings))
                ? 0
                : throw new System.Text.RegularExpressions.RegexMatchTimeoutException("text", "pattern", TimeSpan.FromMilliseconds(200));
    }

    private sealed class CountingTimeProvider : TimeProvider
    {
        private int _readings;

        public int Readings => _readings;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            Interlocked.Increment(ref _readings);
            return 0;
        }
    }
}
