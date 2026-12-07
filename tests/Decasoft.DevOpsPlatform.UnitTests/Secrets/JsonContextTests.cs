using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

[TestClass]
public sealed class JsonContextTests
{
    private static readonly string Pw = Password("json-context");

    // A password strong enough on its own to count under any name would hide a name read wrongly as a field.
    private const string Weak = "Xk9!mP2vLq" + "7";

    public static IEnumerable<object[]> Documents =>
    [
        ["property named password", "{\"password\":\"" + Pw + "\"}", 1],
        ["property named client_secret", "{\"client_secret\":\"" + Chars(Alphanumeric, 40, "json-secret") + "\"}", 1],
        ["property named accountKey", "{\"accountKey\":\"" + Chars(Base64, 86, "json-account") + "==\"}", 1],
        ["app setting by name and value", "[{\"name\":\"DB_PASSWORD\",\"value\":\"" + Pw + "\"}]", 3],
        ["kubernetes env entry", "{\"env\":[{\"name\":\"dbPassword\",\"value\":\"" + Pw + "\"}]}", 4],
        ["argument after a password flag", "{\"args\":[\"--password\",\"" + Pw + "\"]}", 2],
        ["arm parameter wrapped in value", "{\"adminPassword\":{\"value\":\"" + Pw + "\"}}", 2],
        ["escaped characters in the value", "{\"password\":\"Xk9\\u0023" + Chars(Alphanumeric, 8, "json-escaped") + "\\u0021q\"}", 1],
        ["a password a person typed", "{\"settings\":{\"dbPassword\":\"hunter2x\"}}", 2],
        ["key vault secret named by its id", "{\"id\":\"https://kv-fake.vault.azure.net/secrets/db/1\",\"value\":\"blue-ocean-7\"}", 3],
        ["key vault value before its id", "{\"value\":\"blue-ocean-7\",\"id\":\"https://kv-fake.vault.azure.net/secrets/db\"}", 1],
        ["argument array with mysql -p", "[\"mysql\",\"-u\",\"root\",\"-p\",\"" + Pw + "\"]", 4],
        ["argument array with sqlcmd -P", "{\"command\":[\"sqlcmd\",\"-S\",\"db\",\"-U\",\"sa\",\"-P\",\"" + Pw + "\"]}", 7],
        ["argument array with curl -u", "[\"curl\",\"-u\",\"admin:" + Pw + "\",\"https://fake.invalid\"]", 2],
        ["a single word under a password name", "{\"password\":\"sunshine\"}", 1],
        ["r5 a string in an array named passwords", "{\"passwords\":[\"" + Pw + "\"]}", 1],
        ["r5 a value under a named parent", "{\"credentials\":{\"prod\":{\"value\":\"" + Pw + "\"}}}", 3],
        ["r5 a value beside type password", "{\"type\":\"password\",\"value\":\"" + Pw + "\"}", 3],
        ["r5 arm securestring default value", "{\"admin\":{\"type\":\"securestring\",\"defaultValue\":\"" + Pw + "\"}}", 4],
        ["r5 arm password default value", "{\"adminPassword\":{\"type\":\"string\",\"defaultValue\":\"" + Pw + "\"}}", 4],
        ["r5 functions default key", "{\"functionKeys\":{\"default\":\"" + Chars(Base64Url, 54, "json-function") + "==\"}}", 2],
        ["r7 a single word in an array named passwords", "{\"passwords\":[\"sunshine\"]}", 1],
        ["r7 a single word as the default under passwords", "{\"passwords\":{\"default\":\"sunshine\"}}", 2],
        ["r7 a name written with the Kelvin sign", "{\"api\u212Aey\":\"" + Chars(Alphanumeric, 40, "json-kelvin") + "\"}", 1],
        ["r20 arm parameter for tomcat, not a name ending in at", "{\"parameters\":{\"adminPasswordForTomcat\":{\"value\":\"" + Weak + "\"}}}", 3],
        ["r20 arm parameter for a grid, not a name ending in id", "{\"parameters\":{\"sqlAdminPasswordGrid\":{\"value\":\"" + Weak + "\"}}}", 3],
        ["r20 upper-case druid password, not a name ending in id", "{\"PASSWORD_DRUID\":\"" + Weak + "\"}", 1],
        ["r20 heritage password, not a name ending in age", "{\"adminPasswordHeritage\":\"" + Weak + "\"}", 1],
    ];

    [TestMethod]
    public void NamesUnderASecretParentAreNotSecrets()
    {
        using var document = JsonDocument.Parse("{\"secrets\":{\"owner\":\"team-billing-01\",\"expires\":\"2027-01-01\"},\"credentials\":[\"kv-billing-01\"],\"tokenSettings\":{\"data\":\"lifetime-60m\"},\"passwordPolicy\":{\"value\":\"Complexity3\"}}");

        Assert.IsFalse(Scanner().ScanJson(document.RootElement).Found);
    }

    [TestMethod]
    [DataRow("{\"secrets\":{\"region\":{\"value\":\"westeurope2\"}}}")]
    [DataRow("{\"passwords\":{\"policy\":{\"value\":\"Complex\"}}}")]
    [DataRow("{\"tokens\":{\"model\":{\"value\":\"claude-opus-4\"}}}")]
    public void AWordUnderANameUnderASecretParentIsNotASecret(string json)
    {
        using var document = JsonDocument.Parse(json);

        var scan = Scanner().ScanJson(document.RootElement);

        Assert.IsEmpty(scan.Hits, string.Join(", ", scan.Hits));
    }

    [TestMethod]
    [DynamicData(nameof(Documents))]
    public void AValueIsJudgedByThePropertyThatNamesIt(string label, string json, int stringIndex)
    {
        using var document = JsonDocument.Parse(json);
        var value = StringAt(document.RootElement, stringIndex);

        var scan = Scanner().ScanJson(document.RootElement);

        Assert.Contains(new JsonSecretHit(stringIndex, InPropertyName: false, SecretKind.KeywordToken, 0, value.Length), scan.Hits, $"{label}: {string.Join(", ", scan.Hits)}");
    }

    [TestMethod]
    public void TheRawJsonTextIsScannedToo()
    {
        var token = "ghp_" + Chars(Alphanumeric, 36, "json-raw");
        using var document = JsonDocument.Parse("{\"note\":\"" + token + "\"}");

        var scan = Scanner().ScanJson(document.RootElement);

        Assert.Contains(SecretKind.GitHubToken, scan.Hits.Where(hit => hit.StringIndex == JsonSecretHit.RawText).Select(hit => hit.Kind).ToList());
    }

    [TestMethod]
    public void ANameThatOnlyMentionsAPasswordDoesNotMakeItsValueASecret()
    {
        using var document = JsonDocument.Parse("{\"passwordPolicies\":\"DisablePasswordExpiration\",\"passwordProfile\":{\"forceChangePasswordNextSignIn\":true}}");

        Assert.IsFalse(Scanner().ScanJson(document.RootElement).Found);
    }

    private static string StringAt(JsonElement root, int wanted)
    {
        var strings = new List<string>();
        Collect(root);
        return strings[wanted];

        void Collect(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        strings.Add(property.Name);
                        Collect(property.Value);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                    {
                        Collect(item);
                    }

                    break;
                case JsonValueKind.String:
                    strings.Add(element.GetString()!);
                    break;
                default:
                    break;
            }
        }
    }

    private static SecretScanner Scanner() => new(CanarySet.None, new FakeTimeProvider());
}
