using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.UnitTests.Secrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

[TestClass]
public sealed class ApprovalBundleTests
{
    // Confirmed with an independent RFC 8785 implementation (Node.js: keys sorted by UTF-16 code unit, JSON.stringify
    // for every value) over the same document. A change here means every approval given so far no longer matches.
    private const string GoldenSha256 = "b324c28fcdc28c96434794260e4e3eb31d3215d599d27afedcd6abb59c7bc23f";

    [TestMethod]
    public void TheGoldenBundleHasItsRecordedHash()
    {
        var bundle = DeploymentFixture.Generate().Bundle;

        Assert.AreEqual(GoldenSha256, bundle.Sha256);
    }

    [TestMethod]
    public void TheHashIsTheCanonicalJsonHashOfTheBundleDocument()
    {
        var bundle = DeploymentFixture.Generate().Bundle;

        Assert.AreEqual(bundle.Sha256, ApprovalBundle.HashOf(bundle.Document()));
    }

    [TestMethod]
    public void TheDocumentHoldsEveryFieldTheTicketNames()
    {
        var document = DeploymentFixture.Generate().Bundle.Document();

        CollectionAssert.AreEquivalent(
            new List<string>
            {
                "schemaVersion", "blueprint", "template", "templateSha256", "parameters", "parametersSha256", "scope", "environmentId", "stackName",
                "actionOnUnmanage", "denySettings", "bicepVersion", "generatorVersion",
            },
            document.Select(property => property.Key).ToList());
        Assert.AreEqual(ApprovalBundle.CurrentSchemaVersion, (int)document["schemaVersion"]!);
        Assert.AreEqual("storage-private", (string)document["blueprint"]!["key"]!);
        Assert.AreEqual(1, (int)document["blueprint"]!["version"]!);
        Assert.AreEqual(DeploymentFixture.Subscription.ToString("D"), (string)document["scope"]!["subscriptionId"]!);
        Assert.AreEqual("rg-billing-dev", (string)document["scope"]!["resourceGroup"]!);
        Assert.AreEqual(DeploymentFixture.EnvironmentId, (int)document["environmentId"]!);
        Assert.AreEqual("stack-billing.e7.storage-private.stbilling01", (string)document["stackName"]!);
        Assert.AreEqual("detachAll", (string)document["actionOnUnmanage"]!);
        Assert.AreEqual("none", (string)document["denySettings"]!["mode"]!);
        Assert.AreEqual(BlueprintRegistry.BicepVersion, (string)document["bicepVersion"]!);
        Assert.AreEqual(DeploymentScriptGenerator.Version, (int)document["generatorVersion"]!);
        Assert.AreEqual("stbilling01", (string)document["parameters"]!["accountName"]!["value"]!);
        Assert.AreEqual("Microsoft.Storage/storageAccounts", (string)document["template"]!["resources"]![0]!["type"]!);
    }

    [TestMethod]
    public void TheFileHashesAreThoseOfTheExactBytesTheScriptsCheck()
    {
        var generated = DeploymentFixture.Generate();

        Assert.AreEqual(Sha256Of(generated.Template.Content), generated.Bundle.TemplateSha256);
        Assert.AreEqual(Sha256Of(generated.Parameters.Content), generated.Bundle.ParametersSha256);
        Assert.AreEqual(BlueprintRegistry.StoragePrivate.TemplateSha256, generated.Bundle.TemplateSha256);
        Assert.AreEqual(PreparedDeployment.TemplateFileName, generated.Template.Name);
        Assert.AreEqual(PreparedDeployment.ParametersFileName, generated.Parameters.Name);
    }

    [TestMethod]
    public void TheSameInputsGiveTheSameHash()
    {
        Assert.AreEqual(DeploymentFixture.Generate().Bundle.Sha256, DeploymentFixture.Generate().Bundle.Sha256);
    }

    [TestMethod]
    public void KeysInAnotherOrderGiveTheSameHash()
    {
        var document = DeploymentFixture.Generate().Bundle.Document();

        var reordered = Reversed(document);

        Assert.AreNotEqual(document.ToJsonString(), reordered.ToJsonString());
        Assert.AreEqual(ApprovalBundle.HashOf(document), ApprovalBundle.HashOf(reordered));
    }

    // Every leaf of the document, the template's included: none of them can change without a new approval.
    [TestMethod]
    public void ChangingAnySingleValueChangesTheHash()
    {
        var document = DeploymentFixture.Generate().Bundle.Document();
        var original = ApprovalBundle.HashOf(document);
        var paths = Leaves(document, "$").ToList();

        var unchanged = paths.Where(path => ApprovalBundle.HashOf(Changed(document, path)) == original).ToList();

        Assert.IsGreaterThan(40, paths.Count);
        Assert.IsEmpty(unchanged, string.Join(", ", unchanged.Select(path => string.Join(".", path))));
    }

    [TestMethod]
    public void EachInputTheApproverSeesChangesTheHash()
    {
        var baseline = DeploymentFixture.Generate().Bundle.Sha256;
        var other = new[]
        {
            DeploymentFixture.Generate(scope: ResourceGroupScope.Create(Guid.Parse("2b1f6c2e-5a7d-4e8f-9c3b-2d4a6e8f0a1c"), "rg-billing-dev")).Bundle.Sha256,
            DeploymentFixture.Generate(scope: ResourceGroupScope.Create(DeploymentFixture.Subscription, "rg-billing-test")).Bundle.Sha256,
            DeploymentFixture.Generate(DeploymentFixture.Prepare(DeploymentFixture.Values(accountName: "stbilling02"))).Bundle.Sha256,
            DeploymentFixture.Generate(DeploymentFixture.Prepare(DeploymentFixture.Values(sku: "Standard_ZRS"))).Bundle.Sha256,
            DeploymentFixture.Generate(DeploymentFixture.Prepare(projectKey: "payroll")).Bundle.Sha256,
            DeploymentFixture.Generate(DeploymentFixture.Prepare(environmentName: "test")).Bundle.Sha256,
            DeploymentFixture.Generate(DeploymentFixture.Prepare(environmentId: 8)).Bundle.Sha256,
            DeploymentFixture.Generate(settings: new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyWriteAndDelete)).Bundle.Sha256,
            DeploymentFixture.Generate(settings: new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyDelete)).Bundle.Sha256,
            DeploymentFixture.Generate(settings: new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyDelete, applyToChildScopes: true)).Bundle.Sha256,
            DeploymentFixture.Generate(settings: new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyDelete, excludedPrincipals: [DeploymentFixture.Principal])).Bundle.Sha256,
        };

        Assert.HasCount(other.Length + 1, other.Append(baseline).Distinct());
    }

    // Built without the generator, which refuses every mode but detachAll until a preview can show what the others delete.
    [TestMethod]
    public void EachUnmanageActionGivesItsOwnHash()
    {
        var prepared = DeploymentFixture.Prepare();

        var hashes = new[] { ActionOnUnmanage.DetachAll, ActionOnUnmanage.DeleteResources, ActionOnUnmanage.DeleteAll }
            .Select(action => ApprovalBundle.Create(prepared, new StackSettings(action, DenySettingsMode.None), DeploymentScriptGenerator.Version).Sha256)
            .ToList();

        Assert.AreEqual(GoldenSha256, hashes[0]);
        Assert.HasCount(3, hashes.Distinct());
    }

    [TestMethod]
    public void TheGeneratorScansTheParametersAgainBeforeABundleExists()
    {
        var generator = DeploymentFixture.Generator(new SecretEverywhere());

        var error = Assert.ThrowsExactly<DomainException>(() => generator.Generate(DeploymentFixture.Prepare(), StackSettings.Default));

        Assert.AreEqual(DeploymentErrorCodes.SecretInParameters, error.Code);
    }

    [TestMethod]
    public void TheGeneratorRefusesParametersItsSecretScanCouldNotFinishInTimeAsOutOfTimeNotAsASecret()
    {
        var generator = DeploymentFixture.Generator(StoppedScanners.OutOfTime());

        var error = Assert.ThrowsExactly<DomainException>(() => generator.Generate(DeploymentFixture.Prepare(), StackSettings.Default));

        Assert.AreEqual(DeploymentErrorCodes.ScriptScanOutOfTime, error.Code);
        Assert.DoesNotContain(DeploymentFixture.AccountName, error.Message);
    }

    [TestMethod]
    public void TheGeneratorRefusesParametersTooLongForItsSecretScanAsTooLongNotAsASecret()
    {
        var generator = DeploymentFixture.Generator(new TooLongEverywhere());

        var error = Assert.ThrowsExactly<DomainException>(() => generator.Generate(DeploymentFixture.Prepare(), StackSettings.Default));

        Assert.AreEqual(DeploymentErrorCodes.ScriptScanTooLong, error.Code);
        Assert.DoesNotContain(DeploymentFixture.AccountName, error.Message);
    }

    private static string Sha256Of(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static JsonNode Reversed(JsonNode node) => node switch
    {
        JsonObject value => new JsonObject(value.Reverse().Select(property => KeyValuePair.Create(property.Key, (JsonNode?)Reversed(property.Value!)))),
        JsonArray value => new JsonArray([.. value.Select(item => (JsonNode?)Reversed(item!))]),
        _ => node.DeepClone(),
    };

    private static IEnumerable<object[]> Leaves(JsonNode node, object step) => node switch
    {
        JsonObject value when value.Count > 0 => value.SelectMany(property => Leaves(property.Value!, property.Key).Select(path => (object[])[.. path, step])),
        JsonArray value when value.Count > 0 => value.SelectMany((item, index) => Leaves(item!, index).Select(path => (object[])[.. path, step])),
        _ => [[step]],
    };

    // A path lists its steps from the leaf up to "$".
    private static JsonNode Changed(JsonNode document, object[] path)
    {
        var copy = document.DeepClone();
        var parent = copy;
        for (var index = path.Length - 2; index > 0; index--)
        {
            parent = Step(parent, path[index]);
        }

        var leaf = Step(parent, path[0]);
        JsonNode replacement = leaf switch
        {
            JsonObject => new JsonObject { ["added"] = 1 },
            JsonArray => new JsonArray(1),
            JsonValue value when value.TryGetValue(out string? text) => text + "x",
            JsonValue value when value.TryGetValue(out bool flag) => !flag,
            JsonValue value => double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture) + 1,
            _ => "x",
        };

        if (parent is JsonObject parentObject)
        {
            parentObject[(string)path[0]] = replacement;
        }
        else
        {
            parent.AsArray()[(int)path[0]] = replacement;
        }

        return copy;
    }

    private static JsonNode Step(JsonNode node, object step) => step is string name ? node[name]! : node[(int)step]!;
}
