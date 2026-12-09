using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.UnitTests.Blueprints;
using Decasoft.DevOpsPlatform.UnitTests.Secrets;
using Microsoft.Extensions.Time.Testing;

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
        Assert.AreEqual("stack-billing.e7.storage-private.stbilling01", prepared.StackName.Value);
        Assert.AreEqual(DeploymentFixture.EnvironmentId, prepared.EnvironmentId);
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

    // The template's environmentName parameter takes 1 to 64 characters.
    [TestMethod]
    public void AnEnvironmentNameTheTemplateWouldRefuseIsRefused()
    {
        string?[] names = [null, string.Empty, new string('e', 65)];

        var codes = names.Select(name => Refused(DeploymentFixture.Inputs(environmentName: name!))).ToList();

        Assert.IsTrue(codes.All(code => code == DeploymentErrorCodes.EnvironmentNameInvalid), string.Join(", ", codes));
        Assert.Contains($"\"{new string('e', 64)}\"", DeploymentFixture.Prepare(environmentName: new string('e', 64)).ParametersJson);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public void AnEnvironmentIdBelowOneIsRefused(int environmentId)
    {
        Assert.AreEqual(DeploymentErrorCodes.EnvironmentIdInvalid, Refused(DeploymentFixture.Inputs(environmentId: environmentId)));
    }

    [TestMethod]
    public void EnvironmentsNamedAlikeGetTheirOwnStacks()
    {
        var first = DeploymentFixture.Prepare(environmentName: "Prod West", environmentId: 3);
        var second = DeploymentFixture.Prepare(environmentName: "prod-west", environmentId: 4);

        Assert.AreEqual("stack-billing.e3.storage-private.stbilling01", first.StackName.Value);
        Assert.AreEqual("stack-billing.e4.storage-private.stbilling01", second.StackName.Value);
    }

    // Environment names are free text for people; only the environment's key reaches the stack name.
    [TestMethod]
    [DataRow("Prod West")]
    [DataRow("Producción (EU)")]
    [DataRow("$(id); echo '")]
    public void AnEnvironmentNameIsFreeTextAndGoesOnlyIntoTheParameters(string environmentName)
    {
        var prepared = PreparedDeployment.Prepare(BlueprintFiles.Gate(), DeploymentFixture.Inputs(environmentName: environmentName));

        using var parameters = JsonDocument.Parse(prepared.ParametersJson);
        Assert.AreEqual(environmentName, parameters.RootElement.GetProperty(PlatformParameters.EnvironmentName).GetProperty("value").GetString());
        Assert.DoesNotContain(environmentName, prepared.StackName.Value);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public void ARequestIdBelowOneIsRefused(int requestId)
    {
        Assert.AreEqual(DeploymentErrorCodes.RequestIdInvalid, Refused(DeploymentFixture.Inputs(requestId: requestId)));
    }

    // With storage-private, a 32-character key and a 24-character account name leave room for a 9-digit environment ID.
    [TestMethod]
    public void ANineDigitEnvironmentIdFitsAndATenDigitOneIsRefusedWithTheLongestKeyAndName()
    {
        var values = DeploymentFixture.Values(accountName: new string('s', 24));
        var projectKey = new string('p', 32);

        var longest = DeploymentFixture.Prepare(values, projectKey: projectKey, environmentId: 999_999_999);

        Assert.AreEqual($"stack-{projectKey}.e999999999.storage-private.{new string('s', 24)}", longest.StackName.Value);
        Assert.HasCount(StackName.MaxLength, longest.StackName.Value);
        Assert.AreEqual(DeploymentErrorCodes.StackNameInvalid, Refused(DeploymentFixture.Inputs(values, projectKey: projectKey, environmentId: 1_000_000_000)));
    }

    // A preview sends params.json to Azure, so a value the bundle would refuse never gets that far.
    [TestMethod]
    public void AParametersFileTheSecretScannerFlagsIsRefusedBeforeAPreviewCanSendIt()
    {
        var error = Assert.ThrowsExactly<DomainException>(() => DeploymentFixture.Prepare(environmentName: "AKIAIOSFODNN7EXAMPLE"));

        Assert.AreEqual(DeploymentErrorCodes.SecretInParameters, error.Code);
        Assert.DoesNotContain("AKIAIOSFODNN7EXAMPLE", error.Message);
    }

    [TestMethod]
    [DataRow(ScanAnswers.Secret, DeploymentErrorCodes.SecretInParameters)]
    [DataRow(ScanAnswers.OutOfTime, DeploymentErrorCodes.ParametersScanOutOfTime)]
    [DataRow(ScanAnswers.TooLong, DeploymentErrorCodes.ParametersScanTooLong)]
    public void AParametersFileIsRefusedWithTheCodeForWhatItsSecretScanAnswered(string answer, string code)
    {
        var gate = new TemplateGate(new ParametersOnly(ScanAnswers.Scanner(answer)));

        var error = Assert.ThrowsExactly<DomainException>(() => PreparedDeployment.Prepare(gate, DeploymentFixture.Inputs()));

        Assert.AreEqual(code, error.Code);
        Assert.DoesNotContain(DeploymentFixture.AccountName, error.Message);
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

    // The value stays one text everywhere it is stored; only the template's parameter is an array, one network rule each.
    [TestMethod]
    [DataRow("20.42.1.7,52.160.9.1", new[] { "20.42.1.7", "52.160.9.1" })]
    [DataRow("", new string[0])]
    public void AnAddressListIsWrittenAsAnArrayOfItsAddresses(string allowedAddresses, string[] expected)
    {
        var prepared = PrepareAppService(AppServicePrivateTests.ValidValues(allowedAddresses: allowedAddresses));

        using var file = JsonDocument.Parse(prepared.ParametersFile);
        using var json = JsonDocument.Parse(prepared.ParametersJson);

        foreach (var parameters in new[] { file.RootElement.GetProperty("parameters"), json.RootElement })
        {
            var value = parameters.GetProperty("allowedAddresses").GetProperty("value");
            Assert.AreEqual(JsonValueKind.Array, value.ValueKind);
            CollectionAssert.AreEqual(expected, value.EnumerateArray().Select(address => address.GetString()).ToArray());
        }

        Assert.AreEqual(JsonValueKind.String, file.RootElement.GetProperty("parameters").GetProperty("appName").GetProperty("value").ValueKind);
    }

    [TestMethod]
    public void AFullAddressListPassesTheSecretScanOfTheParameters()
    {
        var addresses = string.Join(',', Enumerable.Range(1, 128).Select(index => $"203.{index}.113.{255 - index}"));

        var prepared = PrepareAppService(AppServicePrivateTests.ValidValues(allowedAddresses: addresses));

        using var file = JsonDocument.Parse(prepared.ParametersFile);
        Assert.AreEqual(128, file.RootElement.GetProperty("parameters").GetProperty("allowedAddresses").GetProperty("value").GetArrayLength());
    }

    [TestMethod]
    public void AnAddressListTheFieldRefusesNeverReachesTheParameters()
    {
        var inputs = DeploymentFixture.Inputs(AppServicePrivateTests.ValidValues(allowedAddresses: "0.0.0.0")) with { BlueprintKey = "appservice-private" };

        Assert.AreEqual(BlueprintErrorCodes.AddressNotPublic, Refused(inputs));
    }

    private static PreparedDeployment PrepareAppService(Dictionary<string, string?> values) =>
        PreparedDeployment.Prepare(BlueprintFiles.Gate(), DeploymentFixture.Inputs(values) with { BlueprintKey = "appservice-private" });

    private static string Refused(DeploymentInputs inputs) =>
        Assert.ThrowsExactly<DomainException>(() => PreparedDeployment.Prepare(BlueprintFiles.Gate(), inputs)).Code;

    /// <summary>Hands the parameters file to <paramref name="parameters"/>, and the template to a scanner that finishes, so the gate passes it.</summary>
    private sealed class ParametersOnly(ISecretScanner parameters) : ISecretScanner
    {
        private readonly SecretScanner _finishing = new(CanarySet.None, new FakeTimeProvider());

        public SecretScan Scan(string text) => _finishing.Scan(text);

        public JsonSecretScan ScanJson(JsonElement json) =>
            json.TryGetProperty("$schema", out var schema) && schema.GetString()!.Contains("deploymentParameters", StringComparison.Ordinal)
                ? parameters.ScanJson(json)
                : _finishing.ScanJson(json);
    }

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
