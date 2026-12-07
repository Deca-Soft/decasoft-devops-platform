using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.UnitTests.Blueprints;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

[TestClass]
public sealed class PreparedDeploymentTests
{
    private const string ExpectedParameters = """
        {
          "accountName": { "value": "stbilling01" },
          "sku": { "value": "Standard_LRS" },
          "projectKey": { "value": "billing" },
          "environmentName": { "value": "dev" },
          "requestId": { "value": 42 }
        }
        """;

    [TestMethod]
    public void TheParametersFileHoldsExactlyTheValidatedValuesAndThePlatformValues()
    {
        var prepared = DeploymentFixture.Prepare();

        using var file = JsonDocument.Parse(prepared.ParametersFile);

        Assert.AreEqual("https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#", file.RootElement.GetProperty("$schema").GetString());
        Assert.AreEqual("1.0.0.0", file.RootElement.GetProperty("contentVersion").GetString());
        Assert.AreEqual(3, file.RootElement.EnumerateObject().Count());
        Assert.IsTrue(DeploymentFixture.SameJson(ExpectedParameters, file.RootElement.GetProperty("parameters").GetRawText()), prepared.ParametersFile);
        Assert.IsTrue(DeploymentFixture.SameJson(ExpectedParameters, prepared.ParametersJson), prepared.ParametersJson);
    }

    // The file's bytes are hashed into the script, so they never depend on the machine that wrote them.
    [TestMethod]
    public void TheParametersFileUsesLineFeedsOnly()
    {
        var prepared = DeploymentFixture.Prepare();

        Assert.DoesNotContain("\r", prepared.ParametersFile);
        Assert.EndsWith("\n", prepared.ParametersFile);
    }

    [TestMethod]
    public void TheTemplateIsTheRegistryBlueprintsEmbeddedTemplate()
    {
        var prepared = DeploymentFixture.Prepare();

        Assert.AreSame(BlueprintRegistry.StoragePrivate, prepared.Blueprint);
        Assert.AreEqual(BlueprintRegistry.StoragePrivate.ReadTemplateJson(), prepared.TemplateJson);
        Assert.AreEqual("stack-billing-dev-stbilling01", prepared.StackName.Value);
    }

    [TestMethod]
    public void AnUnknownBlueprintIsRefused()
    {
        var inputs = DeploymentFixture.Inputs() with { BlueprintVersion = 99 };

        var error = Assert.ThrowsExactly<DomainException>(() => PreparedDeployment.Prepare(BlueprintFiles.Gate(), inputs));

        Assert.AreEqual(DeploymentErrorCodes.BlueprintUnknown, error.Code);
        Assert.AreEqual(DomainErrorKind.NotFound, error.Kind);
    }

    [TestMethod]
    public void TheTemplateGateRunsBeforeADeploymentExists()
    {
        var gate = new TemplateGate(new SecretEverywhere());

        var error = Assert.ThrowsExactly<DomainException>(() => PreparedDeployment.Prepare(gate, DeploymentFixture.Inputs()));

        Assert.AreEqual(TemplateGateCodes.SecretLiteral, error.Code);
    }

    [TestMethod]
    public void ValuesTheValidatorRefusesNeverBecomeADeployment()
    {
        Assert.AreEqual(BlueprintErrorCodes.ParameterCharacters, Refused(DeploymentFixture.Inputs(DeploymentFixture.Values(accountName: "UPPER"))));
        Assert.AreEqual(BlueprintErrorCodes.ParameterNotAllowed, Refused(DeploymentFixture.Inputs(DeploymentFixture.Values(sku: "Premium_LRS"))));
        Assert.AreEqual(BlueprintErrorCodes.ParameterMissing, Refused(DeploymentFixture.Inputs(new Dictionary<string, string?> { ["sku"] = "Standard_LRS" })));
        Assert.AreEqual(BlueprintErrorCodes.ParameterUnknown, Refused(DeploymentFixture.Inputs(new Dictionary<string, string?>(DeploymentFixture.Values()) { [PlatformParameters.ProjectKey] = "other" })));
    }

    // An unknown name is caller text and may hold anything, so the message names only the codes.
    [TestMethod]
    public void TheRefusalNeverRepeatsAnUnknownFieldName()
    {
        var values = new Dictionary<string, string?>(DeploymentFixture.Values()) { ["password=hunter2"] = "x" };

        var error = Assert.ThrowsExactly<DomainException>(() => PreparedDeployment.Prepare(BlueprintFiles.Gate(), DeploymentFixture.Inputs(values)));

        Assert.AreEqual(BlueprintErrorCodes.ParameterUnknown, error.Code);
        Assert.DoesNotContain("hunter2", error.Message);
    }

    [TestMethod]
    [DataRow("a")]
    [DataRow("has space")]
    [DataRow("billing\n")]
    [DataRow("billing;rm")]
    [DataRow("abcdefghijklmnopqrstuvwxyz0123456")]
    public void AProjectKeyThatIsNotAStackNameSegmentIsRefused(string projectKey)
    {
        Assert.AreEqual(DeploymentErrorCodes.ProjectKeyInvalid, Refused(DeploymentFixture.Inputs(projectKey: projectKey)));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("Prod West")]
    [DataRow("dev\n")]
    [DataRow("$(id)")]
    public void AnEnvironmentNameThatIsNotAStackNameSegmentIsRefused(string environmentName)
    {
        Assert.AreEqual(DeploymentErrorCodes.EnvironmentNameInvalid, Refused(DeploymentFixture.Inputs(environmentName: environmentName)));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public void ARequestIdBelowOneIsRefused(int requestId)
    {
        Assert.AreEqual(DeploymentErrorCodes.RequestIdInvalid, Refused(DeploymentFixture.Inputs(requestId: requestId)));
    }

    [TestMethod]
    public void AStackNameLongerThanAzureAllowsIsRefused()
    {
        var inputs = DeploymentFixture.Inputs(projectKey: new string('p', 32), environmentName: new string('e', 40));

        Assert.AreEqual(DeploymentErrorCodes.StackNameInvalid, Refused(inputs));
    }

    // Validating one reading of the caller's values and writing another would put unchecked text in params.json.
    [TestMethod]
    public void TheValuesValidatedAreTheValuesWritten()
    {
        var values = new ShiftingValues(DeploymentFixture.Values(), DeploymentFixture.Values(accountName: "x'; rm -rf / #"));

        var prepared = PreparedDeployment.Prepare(BlueprintFiles.Gate(), DeploymentFixture.Inputs(values));

        Assert.IsTrue(DeploymentFixture.SameJson(ExpectedParameters, prepared.ParametersJson), prepared.ParametersJson);
    }

    [TestMethod]
    public void ChangingTheCallersValuesAfterwardsChangesNothing()
    {
        var values = DeploymentFixture.Values();
        var prepared = DeploymentFixture.Prepare(values);

        values["accountName"] = "changed";

        Assert.IsTrue(DeploymentFixture.SameJson(ExpectedParameters, prepared.ParametersJson), prepared.ParametersJson);
    }

    // A caller's dictionary can enumerate one name twice; which value counts would be unclear.
    [TestMethod]
    public void AFieldGivenTwiceIsRefused()
    {
        KeyValuePair<string, string?>[] repeated = [.. DeploymentFixture.Values(), KeyValuePair.Create<string, string?>("accountName", "stother01")];
        var values = new ShiftingValues(repeated, DeploymentFixture.Values());

        Assert.AreEqual(DeploymentErrorCodes.ParameterRepeated, Refused(DeploymentFixture.Inputs(values)));
    }

    private static string Refused(DeploymentInputs inputs) =>
        Assert.ThrowsExactly<DomainException>(() => PreparedDeployment.Prepare(BlueprintFiles.Gate(), inputs)).Code;

    /// <summary>Answers with the first values on the first enumeration and with the second ones on every later read.</summary>
    private sealed class ShiftingValues(IEnumerable<KeyValuePair<string, string?>> first, Dictionary<string, string?> later) : IReadOnlyDictionary<string, string?>
    {
        private int _reads;

        private IEnumerable<KeyValuePair<string, string?>> Current => Interlocked.Increment(ref _reads) == 1 ? first : later;

        public string? this[string key] => later[key];

        public IEnumerable<string> Keys => later.Keys;

        public IEnumerable<string?> Values => later.Values;

        public int Count => later.Count;

        public bool ContainsKey(string key) => later.ContainsKey(key);

        public bool TryGetValue(string key, [MaybeNullWhen(false)] out string? value) => later.TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<string, string?>> GetEnumerator() => Current.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
