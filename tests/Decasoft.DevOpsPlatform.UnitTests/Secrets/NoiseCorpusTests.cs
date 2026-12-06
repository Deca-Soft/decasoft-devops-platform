using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

// Ordinary text that must stay clean. Over-matching is allowed elsewhere, but each row here was a false hit a round found.
[TestClass]
public sealed class NoiseCorpusTests
{
    public static IEnumerable<object[]> Rows =>
    [
        ["python environment lookup", "password = os.environ[\"DB_PASSWORD\"]"],
        ["python getenv", "api_key = os.getenv(\"API_KEY\")"],
        ["function call", "token = get_token(client_id)"],
        ["request header lookup", "secret = request.headers.get(\"X-Secret\")"],
        ["arm parameter reference", "\"adminPassword\": \"[parameters('adminPassword')]\""],
        ["arm listkeys", "\"accountKey\": \"[listKeys(resourceId('Microsoft.Storage/storageAccounts', 'stfake'), '2023-01-01').keys[0].value]\""],
        ["jinja variable", "password: {{ db_password }}"],
        ["shell variable", "password: ${DB_PASSWORD}"],
        ["graph password profile", "\"passwordProfile\": {\"forceChangePasswordNextSignIn\": true}"],
        ["graph password policies", "\"passwordPolicies\": \"DisablePasswordExpiration\""],
        ["azure credential type", "credential: DefaultAzureCredential"],
        ["azure credential constructed", "credential = DefaultAzureCredential()"],
        ["redacted", "password: [REDACTED]"],
        ["masked", "password: ***"],
        ["masked token", "\"token\": \"***\""],
        ["database primary key", "primary_key=order_id"],
        ["pipeline cache key", "key: 'npm | \"$(Agent.OS)\" | package-lock.json'"],
        ["pipeline cache key unquoted", "key: npm | \"$(Agent.OS)\" | package-lock.json"],
        ["hash in a value field", "{\"name\":\"contentHash\",\"value\":\"" + Chars(Base64, 43, "hash") + "=\"}"],
        ["letters-only base32 run", Chars("abcdefghijklmnopqrstuvwxyz", 52, "letters")],
        ["passed", "All 42 tests passed: build ok."],
        ["passenger", "passenger: Ana Garc\u00EDa"],
        ["bypass", "bypass=true"],
        ["password field label", "Password: Required"],
        ["password reset", "Password reset email sent to the user."],
        ["secret in a sentence", "The secret is that nobody reads it."],
        ["key vault secret name", "secretName: kv-billing-secret-2024abc"],
        ["token url", "tokenUrl: https://login.invalid/oauth2/v2.0/token"],
        ["inventory text", "Storage account stfake01 in rg-billing-test (westeurope), tags: owner=team-billing, costCenter=4711."],
        ["resource id", "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-billing-test/providers/Microsoft.Storage/storageAccounts/stfake01"],
        ["tags as key and value", "[{\"key\":\"costCenter\",\"value\":\"4711\"},{\"key\":\"owner\",\"value\":\"team-billing\"}]"],
        ["password from a pipeline variable", "Server=fake.invalid;Password=$(DbPassword);"],
        ["password template", "Server=fake.invalid;Password={your-password};"],
        ["windows variable", "set PASSWORD=%DB_PASSWORD%"],
        ["password-stdin", "cat pw.txt | docker login --password-stdin -u ci registry.fake.invalid"],
        ["echo of a variable", "echo $REGISTRY_PASSWORD | docker login --password-stdin -u ci registry.fake.invalid"],
        ["mkdir", "mkdir -p /tmp/build/output"],
        ["docker port", "docker run -p 8080:80 nginx"],
        ["scp port", "scp -P 22 file.txt host:/tmp"],
        ["https url", "https://learn.microsoft.com/azure/storage/common/storage-account-keys-manage"],
        ["url with a port", "https://fake.invalid:8443/health"],
        ["git ssh remote", "git@github.com:org/repo.git"],
        ["percent text", "Done: 50% of 120 resources scanned."],
        ["ampersand text", "Billing & cost management, R&D"],
        ["sql query", "SELECT Name, PasswordHash IS NOT NULL AS HasPassword FROM Users WHERE Id = 3;"],
        ["guid", "Subscription 3f2b8c1e-4d5a-4b6c-9e7f-0a1b2c3d4e5f was scanned."],
        ["base64 of plain text", "SGVsbG8sIHRoaXMgaXMganVzdCBhbiBvcmRpbmFyeSBzZW50ZW5jZS4="],
        ["markdown heading", "## Password rotation"],
        ["spanish sentence", "La clave del \u00E9xito es la constancia."],
    ];

    [TestMethod]
    [DynamicData(nameof(Rows))]
    public void OrdinaryTextStaysClean(string label, string text)
    {
        var scan = new SecretScanner(CanarySet.None, new FakeTimeProvider()).Scan(text);

        Assert.IsEmpty(scan.Hits, $"{label}: {string.Join(", ", scan.Hits)}");
    }
}
