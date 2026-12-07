using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.UnitTests.Secrets;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

[TestClass]
public sealed partial class TemplateGateTests
{
    private const string Owner = "8e3af657-a8ff-443c-a75c-2fe8c4bcb635";
    private const string Reader = "acdd72a7-3385-48ef-bd42-f606fba81ae7";

    private const string Storage = """
        { "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "location": "[resourceGroup().location]", "kind": "StorageV2", "sku": { "name": "Standard_LRS" } }
        """;

    private const string ListKeys = "listKeys(resourceId('Microsoft.Storage/storageAccounts', 'stfake'), '2025-06-01').keys[0].value";

    private static readonly TemplateAllowList StorageOnly = new([new("Microsoft.Storage/storageAccounts", "2025-06-01")], []);

    [TestMethod]
    public void ATemplateOfAllowedResourcesPasses()
    {
        var result = Check(Template(Storage), StorageOnly);

        Assert.IsTrue(result.Passed);
    }

    [TestMethod]
    public void TypeAndApiVersionCompareIgnoringCaseAsArmDoes()
    {
        var result = Check(Template("""{ "type": "microsoft.storage/STORAGEACCOUNTS", "apiVersion": "2025-06-01", "name": "stfake" }"""), StorageOnly);

        Assert.IsTrue(result.Passed);
    }

    [TestMethod]
    public void ADeploymentScriptIsRefusedEvenWhenTheAllowListNamesIt()
    {
        var allowList = new TemplateAllowList([.. StorageOnly.Resources, new("Microsoft.Resources/deploymentScripts", "2023-08-01")], []);

        var result = Check(Template(Storage, """{ "type": "Microsoft.Resources/deploymentScripts", "apiVersion": "2023-08-01", "name": "run", "kind": "AzureCLI", "properties": { "scriptContent": "echo hi" } }"""), allowList);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.DeploymentScript, "resources[1]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("templateLink")]
    [DataRow("TemplateLink")]
    [DataRow("parametersLink")]
    public void ALinkToContentOutsideTheTemplateIsRefusedWherever(string name)
    {
        var storage = $$"""{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "properties": { "{{name}}": { "uri": "https://example.invalid/t.json" } } }""";

        var result = Check(Template(storage), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.TemplateLink, "resources[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void ALinkedModuleIsRefusedAsAModuleAndAsALink()
    {
        var module = """{ "type": "Microsoft.Resources/deployments", "apiVersion": "2025-04-01", "name": "linked", "properties": { "mode": "Incremental", "templateLink": { "uri": "https://example.invalid/t.json" } } }""";

        var result = Check(Template(module), StorageOnly);

        CollectionAssert.AreEquivalent(new[] { TemplateGateCodes.Module, TemplateGateCodes.TemplateLink }, Codes(result));
    }

    // In compiled JSON a registry module is inlined, so whether its reference was pinned can't be told: no module passes.
    [TestMethod]
    public void AnInlineModuleIsRefusedEvenWhenTheAllowListNamesDeployments()
    {
        var allowList = new TemplateAllowList([.. StorageOnly.Resources, new("Microsoft.Resources/deployments", "2025-04-01")], []);
        var module = $$"""{ "type": "Microsoft.Resources/deployments", "apiVersion": "2025-04-01", "name": "inline", "properties": { "mode": "Incremental", "expressionEvaluationOptions": { "scope": "outer" }, "template": {{Template(Storage)}} } }""";

        var result = Check(Template(module), allowList);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.Module, "resources[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("[" + ListKeys + "]", DisplayName = "listKeys")]
    [DataRow("[ListAccountSas(resourceId('Microsoft.Storage/storageAccounts', 'stfake'), '2025-06-01', createObject()).accountSasToken]", DisplayName = "listAccountSas in another case")]
    [DataRow("[concat('key=', " + ListKeys + ")]", DisplayName = "inside another function")]
    [DataRow("[list(resourceId('Microsoft.Web/sites/config', 'app', 'appsettings'), '2024-11-01')]", DisplayName = "the bare list function")]
    [DataRow("[listSecrets (resourceId('Microsoft.Web/sites/functions', 'app', 'f'), '2024-11-01')]", DisplayName = "a space before the bracket")]
    public void AListCallInAnOutputIsRefused(string value)
    {
        var result = Check(Template(Storage, outputs: Output(value)), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ListInOutput, "outputs[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void AListCallReachingAnOutputThroughVariablesIsRefused()
    {
        var variables = $$"""{ "inner": "[{{ListKeys}}]", "outer": "[variables('inner')]" }""";

        var result = Check(Template(Storage, outputs: Output("[variables('outer')]"), variables: variables), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ListInOutput, "outputs[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void AListCallReachingAnOutputThroughACopiedVariableIsRefused()
    {
        var variables = $$"""{ "copy": [ { "name": "keys", "count": 1, "input": "[{{ListKeys}}]" } ] }""";

        var result = Check(Template(Storage, outputs: Output("[variables('keys')[0]]"), variables: variables), StorageOnly);

        Assert.AreEqual(TemplateGateCodes.ListInOutput, Assert.ContainsSingle(result.Findings).Code);
    }

    // The gate can't tell which variable a computed name reads, so it assumes the worst.
    [TestMethod]
    public void AnOutputReadingAVariableByAComputedNameIsRefused()
    {
        var result = Check(Template(Storage, outputs: Output("[variables(concat('a', 'b'))]"), variables: """{ "ab": "x" }"""), StorageOnly);

        Assert.AreEqual(TemplateGateCodes.ListInOutput, Assert.ContainsSingle(result.Findings).Code);
    }

    [TestMethod]
    public void AnOutputOfIdsAndVariablesWithoutAListCallPasses()
    {
        var outputs = """{ "id": { "type": "string", "value": "[resourceId('Microsoft.Storage/storageAccounts', 'stfake')]" }, "name": { "type": "string", "value": "[variables('name')]" } }""";

        var result = Check(Template(Storage, outputs: outputs, variables: """{ "name": "stfake", "playlist": "a" }"""), StorageOnly);

        Assert.IsTrue(result.Passed, string.Join(", ", result.Findings));
    }

    [TestMethod]
    [DataRow("[reference(resourceId('Microsoft.Storage/storageAccounts', 'stfake'), '2025-06-01', 'Full').properties]", DisplayName = "reference")]
    [DataRow("[references('accounts', 'Full')]", DisplayName = "references")]
    [DataRow("[concat('x', REFERENCE ('stfake').primaryEndpoints.blob)]", DisplayName = "reference in another case inside another function")]
    public void AReferenceCallInAnOutputIsRefused(string value)
    {
        var result = Check(Template(Storage, outputs: Output(value)), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ReferenceInOutput, "outputs[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("""{ "inner": "[reference('stfake').primaryEndpoints]", "outer": "[variables('inner')]" }""", "[variables('outer')]", DisplayName = "through variables")]
    [DataRow("""{ "copy": [ { "name": "ends", "count": 1, "input": "[reference('stfake').primaryEndpoints]" } ] }""", "[variables('ends')[0]]", DisplayName = "through a copied variable")]
    public void AReferenceCallReachingAnOutputThroughVariablesIsRefused(string variables, string value)
    {
        var result = Check(Template(Storage, outputs: Output(value), variables: variables), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ReferenceInOutput, "outputs[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("[reference('account').primaryEndpoints.blob]", TemplateGateCodes.ReferenceInOutput, DisplayName = "reference")]
    [DataRow("[listKeys('account', '2025-06-01').keys[0].value]", TemplateGateCodes.ListInOutput, DisplayName = "listKeys")]
    public void AResourceReadThroughASymbolicNameInAnOutputIsRefused(string value, string code)
    {
        var template = $$"""{ "languageVersion": "2.0", "contentVersion": "1.0.0.0", "resources": { "account": {{Storage}} }, "outputs": {{Output(value)}} }""";

        var result = Check(template, StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(code, "outputs[0]"), Assert.ContainsSingle(result.Findings));
    }

    // The allow-list lets a resource read another one; an output would hand the value to whoever reads the deployment.
    [TestMethod]
    public void AnOutputIsRefusedItsResourceReadEvenWhenTheAllowListNamesTheFunction()
    {
        var allowList = new TemplateAllowList(StorageOnly.Resources, [], ["listKeys", "reference"]);
        var outputs = $$"""{ "key": { "type": "string", "value": "[{{ListKeys}}]" }, "ends": { "type": "object", "value": "[reference('stfake')]" } }""";

        var result = Check(Template(Storage, outputs: outputs), allowList);

        CollectionAssert.AreEquivalent(
            new[] { new TemplateGateFinding(TemplateGateCodes.ListInOutput, "outputs[0]"), new TemplateGateFinding(TemplateGateCodes.ReferenceInOutput, "outputs[1]") },
            result.Findings.ToArray());
    }

    [TestMethod]
    [DataRow("\"properties\": { \"siteConfig\": { \"key\": \"[" + ListKeys + "]\" } }", DisplayName = "listKeys in a nested property")]
    [DataRow("\"properties\": { \"endpoint\": \"[reference(resourceId('Microsoft.Storage/storageAccounts', 'other'), '2025-06-01').primaryEndpoints.blob]\" }", DisplayName = "reference in a property")]
    [DataRow("\"properties\": { \"all\": \"[references('accounts')]\" }", DisplayName = "references in a property")]
    [DataRow("\"properties\": { \"rules\": [ { \"sas\": \"[ListAccountSas('stother', '2025-06-01', createObject()).accountSasToken]\" } ] }", DisplayName = "listAccountSas in another case inside an array")]
    [DataRow("\"tags\": { \"key\": \"[" + ListKeys + "]\" }", DisplayName = "listKeys in a tag")]
    [DataRow("\"tags\": { \"blob\": \"[Reference ('stother').primaryEndpoints.blob]\" }", DisplayName = "reference in a tag in another case with a space")]
    [DataRow("\"location\": \"[reference('stother').primaryLocation]\"", DisplayName = "reference in another member of the resource")]
    public void AResourceReadCallInAResourceIsRefusedUnlessTheAllowListNamesIt(string member)
    {
        var storage = $$"""{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", {{member}} }""";

        var result = Check(Template(storage), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ResourceReadNotAllowed, "resources[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("""{ "key": "[listKeys('stother', '2025-06-01').keys[0].value]" }""", "[variables('key')]", DisplayName = "through a variable")]
    [DataRow("""{ "key": "x" }""", "[variables(concat('k', 'ey'))]", DisplayName = "through a variable the gate can't name")]
    public void AResourceReadCallReachingAResourceThroughVariablesIsRefused(string variables, string value)
    {
        var storage = $$"""{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "properties": { "x": "{{value}}" } }""";

        var result = Check(Template(storage, variables: variables), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ResourceReadNotAllowed, "resources[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void AChildResourceIsCheckedForResourceReadsOnItsOwn()
    {
        var allowList = new TemplateAllowList([.. StorageOnly.Resources, new("Microsoft.Storage/storageAccounts/blobServices", "2025-06-01")], []);
        var storage = $$"""{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "resources": [ { "type": "blobServices", "apiVersion": "2025-06-01", "name": "default", "properties": { "k": "[{{ListKeys}}]" } } ] }""";

        var result = Check(Template(storage), allowList);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ResourceReadNotAllowed, "resources[0].resources[0]"), Assert.ContainsSingle(result.Findings));
    }

    // ARM evaluates an expression in a property name too, as in Application Insights' hidden-link tags.
    [TestMethod]
    [DataRow("[" + ListKeys + "]", DisplayName = "listKeys in a tag key")]
    [DataRow("[reference('stother').primaryEndpoints.blob]", DisplayName = "reference in a tag key")]
    public void AResourceReadCallInAPropertyNameIsRefused(string key)
    {
        var storage = $$"""{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "tags": { "{{key}}": "Resource" } }""";

        var result = Check(Template(storage), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ResourceReadNotAllowed, "resources[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void AResourceReadCallInAPropertyNameReachingAResourceThroughAVariableIsRefused()
    {
        var variables = $$"""{ "tags": { "[{{ListKeys}}]": "Resource" } }""";
        var storage = """{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "tags": "[variables('tags')]" }""";

        var result = Check(Template(storage, variables: variables), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ResourceReadNotAllowed, "resources[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void AListCallInAPropertyNameOfAnOutputIsRefused()
    {
        var outputs = $$"""{ "result": { "type": "object", "value": { "[{{ListKeys}}]": 1 } } }""";

        var result = Check(Template(Storage, outputs: outputs), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ListInOutput, "outputs[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void AListCallInAPropertyNameReachingAnOutputThroughAVariableIsRefused()
    {
        var variables = $$"""{ "map": { "[{{ListKeys}}]": 1 } }""";
        var outputs = """{ "result": { "type": "object", "value": "[variables('map')]" } }""";

        var result = Check(Template(Storage, outputs: outputs, variables: variables), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ListInOutput, "outputs[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void AnExpressionInATagKeyWithoutAResourceReadPasses()
    {
        var storage = """{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "tags": { "[concat('hidden-link:', resourceId('Microsoft.Web/sites', 'app'))]": "Resource" } }""";

        var result = Check(Template(storage), StorageOnly);

        Assert.IsTrue(result.Passed, string.Join(", ", result.Findings));
    }

    [TestMethod]
    public void AResourceReadCallTheAllowListNamesPasses()
    {
        var allowList = new TemplateAllowList(StorageOnly.Resources, [], ["listKeys", "Reference"]);
        var storage = $$"""{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "properties": { "k": "[ListKeys('stother', '2025-06-01').keys[0].value]", "e": "[reference('stother').primaryEndpoints.blob]" } }""";

        var result = Check(Template(storage), allowList);

        Assert.IsTrue(result.Passed, string.Join(", ", result.Findings));
    }

    [TestMethod]
    [DataRow("list", DisplayName = "the bare list function")]
    [DataRow("listKey", DisplayName = "a prefix of the name")]
    [DataRow("references", DisplayName = "references for listKeys")]
    public void TheAllowListLetsOnlyTheFunctionItNamesExactly(string allowed)
    {
        var allowList = new TemplateAllowList(StorageOnly.Resources, [], [allowed]);
        var storage = $$"""{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "properties": { "k": "[{{ListKeys}}]" } }""";

        var result = Check(Template(storage), allowList);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ResourceReadNotAllowed, "resources[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("""{ "keys": "a", "copy": [ { "name": "Keys", "count": 1, "input": "b" } ] }""", DisplayName = "a copied variable named like an earlier one")]
    [DataRow("""{ "copy": [ { "name": "keys", "count": 1, "input": "b" } ], "KEYS": "a" }""", DisplayName = "a variable named like an earlier copied one")]
    [DataRow("""{ "copy": [ { "name": "keys", "count": 1, "input": "a" }, { "name": "keys", "count": 1, "input": "b" } ] }""", DisplayName = "two copied variables of one name")]
    public void ACopiedVariableWhoseNameCollidesWithAnotherIsRefused(string variables)
    {
        var result = Check(Template(Storage, variables: variables), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.Malformed, "$"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow($"[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '{Reader}')]")]
    [DataRow($"[resourceId('Microsoft.Authorization/roleDefinitions', '{Reader}')]")]
    [DataRow($"/providers/Microsoft.Authorization/roleDefinitions/{Reader}")]
    [DataRow($"/subscriptions/00000000-0000-0000-0000-000000000000/providers/Microsoft.Authorization/roleDefinitions/{Reader}")]
    public void ARoleAssignmentOfAnAllowedRolePasses(string roleDefinitionId)
    {
        var result = Check(Template(Storage, RoleAssignment(roleDefinitionId)), ReaderAllowed());

        Assert.IsTrue(result.Passed, string.Join(", ", result.Findings));
    }

    [TestMethod]
    [DataRow($"[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '{Owner}')]", DisplayName = "another role")]
    [DataRow("[parameters('role')]", DisplayName = "a role chosen by a parameter")]
    [DataRow($"[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', variables('{Reader}'))]", DisplayName = "an allowed id read through a variable")]
    [DataRow($"[concat(subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '{Reader}'), '')]", DisplayName = "an allowed id wrapped in a function")]
    [DataRow($"/providers/Microsoft.Authorization/roleDefinitions/{Reader}/x", DisplayName = "a longer path")]
    [DataRow(null, DisplayName = "no role at all")]
    public void ARoleAssignmentOffTheAllowListIsRefused(string? roleDefinitionId)
    {
        var result = Check(Template(Storage, RoleAssignment(roleDefinitionId)), ReaderAllowed());

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.RoleNotAllowed, "resources[1]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void ARoleAssignmentInABlueprintWithoutOneIsRefusedForItsTypeAndItsRole()
    {
        var result = Check(Template(Storage, RoleAssignment($"[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '{Reader}')]")), StorageOnly);

        CollectionAssert.AreEquivalent(new[] { TemplateGateCodes.ResourceTypeNotAllowed, TemplateGateCodes.RoleNotAllowed }, Codes(result));
    }

    [TestMethod]
    public void AResourceTypeOffTheAllowListIsRefused()
    {
        var result = Check(Template(Storage, """{ "type": "Microsoft.Web/sites", "apiVersion": "2024-11-01", "name": "app" }"""), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ResourceTypeNotAllowed, "resources[1]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("\"2023-01-01\"")]
    [DataRow("\"2025-06-01-preview\"")]
    [DataRow("\"[parameters('version')]\"")]
    [DataRow("20250601")]
    public void AnApiVersionOffTheAllowListIsRefused(string apiVersion)
    {
        var result = Check(Template($$"""{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": {{apiVersion}}, "name": "stfake" }"""), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ApiVersionNotAllowed, "resources[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("\"[parameters('type')]\"")]
    [DataRow("null")]
    [DataRow("\"\"")]
    public void ATypeTheGateCannotReadIsRefused(string type)
    {
        var result = Check(Template($$"""{ "type": {{type}}, "apiVersion": "2025-06-01", "name": "x" }"""), StorageOnly);

        Assert.AreEqual(TemplateGateCodes.ResourceTypeNotAllowed, Assert.ContainsSingle(result.Findings).Code);
    }

    [TestMethod]
    public void AChildResourceNestedInItsParentIsCheckedByItsFullType()
    {
        var storage = """{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "resources": [ { "type": "blobServices", "apiVersion": "2025-06-01", "name": "default" } ] }""";

        var result = Check(Template(storage), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.ResourceTypeNotAllowed, "resources[0].resources[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void AnAllowedChildResourceNestedInItsParentPasses()
    {
        var allowList = new TemplateAllowList([.. StorageOnly.Resources, new("Microsoft.Storage/storageAccounts/blobServices", "2025-06-01")], []);
        var storage = """{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "resources": [ { "type": "blobServices", "apiVersion": "2025-06-01", "name": "default" } ] }""";

        var result = Check(Template(storage), allowList);

        Assert.IsTrue(result.Passed, string.Join(", ", result.Findings));
    }

    [TestMethod]
    public void APolicyExemptionIsRefusedEvenWhenTheAllowListNamesIt()
    {
        var allowList = new TemplateAllowList([.. StorageOnly.Resources, new("Microsoft.Authorization/policyExemptions", "2024-12-01-preview")], []);

        var result = Check(Template(Storage, """{ "type": "Microsoft.Authorization/policyExemptions", "apiVersion": "2024-12-01-preview", "name": "skip", "properties": { "exemptionCategory": "Waiver" } }"""), allowList);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.PolicyExemption, "resources[1]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("\"extensions\": { \"graph\": { \"name\": \"MicrosoftGraph\", \"version\": \"1.0.0\" } },", DisplayName = "extensions")]
    [DataRow("\"imports\": { \"k8s\": { \"provider\": \"Kubernetes\", \"version\": \"1.0.0\" } },", DisplayName = "imports")]
    public void ABicepExtensionIsRefused(string declaration)
    {
        var result = Check(Template(Storage, header: declaration), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.Extension, "$"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void AResourceOfAnExtensionIsRefused()
    {
        var resource = """{ "extension": "graph", "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake" }""";

        var result = Check(Template(resource), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.Extension, "resources[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void ResourcesKeyedBySymbolicNameAreCheckedToo()
    {
        var template = $$"""
            { "languageVersion": "2.0", "contentVersion": "1.0.0.0", "resources": { "account": {{Storage}}, "script": { "type": "Microsoft.Resources/deploymentScripts", "apiVersion": "2023-08-01", "name": "run" } } }
            """;

        var result = Check(template, StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.DeploymentScript, "resources[1]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void ASecretInAResourcePropertyIsRefused()
    {
        var storage = $$"""{ "type": "Microsoft.Storage/storageAccounts", "apiVersion": "2025-06-01", "name": "stfake", "properties": { "adminPassword": "{{Password("template-gate")}}" } }""";

        var result = Check(Template(storage), StorageOnly);

        Assert.AreEqual(TemplateGateCodes.SecretLiteral, Assert.ContainsSingle(result.Findings).Code);
    }

    [TestMethod]
    public void ATemplateTheSecretScanCouldNotFinishInTimeIsRefusedAsOutOfTimeNotAsASecret()
    {
        var result = new TemplateGate(StoppedScanners.OutOfTime()).Check(Template(Storage), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.SecretScanOutOfTime, "$"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void ATemplateTooLongForTheSecretScanIsRefusedAsTooLongNotAsASecret()
    {
        var result = new TemplateGate(new TooLongEverywhere()).Check(Template(Storage), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.SecretScanTooLong, "$"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("securestring")]
    [DataRow("secureObject")]
    public void ADefaultValueOnASecureParameterIsRefusedWhateverItHolds(string type)
    {
        var result = Check(Template(Storage, parameters: $$"""{ "plain": { "type": "string", "defaultValue": "x" }, "admin": { "type": "{{type}}", "defaultValue": "x" } }"""), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.SecretLiteral, "parameters[1]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("""{ "admin": { "$ref": "#/definitions/secret", "defaultValue": "x" } }""", """{ "secret": { "type": "securestring" } }""", DisplayName = "a securestring through $ref")]
    [DataRow("""{ "admin": { "$ref": "#/definitions/secret", "defaultValue": {} } }""", """{ "secret": { "type": "secureObject" } }""", DisplayName = "a secureObject through $ref")]
    [DataRow("""{ "admin": { "$ref": "#/definitions/alias", "defaultValue": "x" } }""", """{ "alias": { "$ref": "#/definitions/secret" }, "secret": { "type": "SecureString" } }""", DisplayName = "a $ref to a $ref in another case")]
    [DataRow("""{ "admin": { "type": "object", "properties": { "login": { "type": "string" }, "password": { "type": "securestring" } }, "defaultValue": {} } }""", "{}", DisplayName = "a securestring property of an object")]
    [DataRow("""{ "admin": { "type": "object", "properties": { "inner": { "$ref": "#/definitions/login" } }, "defaultValue": {} } }""", """{ "login": { "type": "object", "properties": { "password": { "type": "securestring" } } } }""", DisplayName = "a securestring two levels down through $ref")]
    [DataRow("""{ "admin": { "type": "array", "items": { "type": "securestring" }, "defaultValue": [] } }""", "{}", DisplayName = "an array of securestring")]
    [DataRow("""{ "admin": { "type": "object", "additionalProperties": { "$ref": "#/definitions/secret" }, "defaultValue": {} } }""", """{ "secret": { "type": "secureObject" } }""", DisplayName = "a map of secureObject")]
    [DataRow("""{ "admin": { "type": "array", "prefixItems": [ { "type": "string" }, { "type": "securestring" } ], "items": false, "defaultValue": [] } }""", "{}", DisplayName = "a tuple holding a securestring")]
    [DataRow("""{ "admin": { "type": "object", "discriminator": { "propertyName": "kind", "mapping": { "plain": { "type": "object", "properties": {} }, "secret": { "$ref": "#/definitions/secret" } } }, "defaultValue": {} } }""", """{ "secret": { "type": "object", "properties": { "kind": { "type": "string" }, "password": { "type": "securestring" } } } }""", DisplayName = "a union with a secure variant")]
    public void ADefaultValueOnATypedSecureParameterIsRefused(string parameters, string definitions)
    {
        var result = Check(Template(Storage, parameters: parameters, header: TypedHeader(definitions)), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.SecretLiteral, "parameters[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    public void ADefaultValueOnATypedParameterWithNothingSecurePasses()
    {
        var parameters = """{ "name": { "$ref": "#/definitions/name", "defaultValue": "x" }, "tree": { "$ref": "#/definitions/node", "defaultValue": {} } }""";
        var definitions = """{ "name": { "type": "string" }, "node": { "type": "object", "properties": { "label": { "$ref": "#/definitions/name" }, "child": { "$ref": "#/definitions/node", "nullable": true } } } }""";

        var result = Check(Template(Storage, parameters: parameters, header: TypedHeader(definitions)), StorageOnly);

        Assert.IsTrue(result.Passed, string.Join(", ", result.Findings));
    }

    [TestMethod]
    [DataRow("#/definitions/missing", DisplayName = "a definition that is not there")]
    [DataRow("https://example.invalid/types.json#/definitions/secret", DisplayName = "a document outside the template")]
    [DataRow("#/parameters/admin", DisplayName = "a place other than definitions")]
    public void ADefaultValueOnAParameterWhoseTypeTheGateCannotResolveIsRefused(string reference)
    {
        var parameters = $$"""{ "admin": { "$ref": "{{reference}}", "defaultValue": "x" } }""";

        var result = Check(Template(Storage, parameters: parameters, header: TypedHeader("""{ "secret": { "type": "securestring" } }""")), StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.Malformed, "parameters[0]"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("escaped in a value")]
    [DataRow("escaped in a name")]
    [DataRow("escaped in a resource type")]
    [DataRow("raw in a value")]
    [DataRow("raw in a name")]
    public void AnUnpairedSurrogateIsRefusedAsMalformed(string where)
    {
        var template = UnpairedSurrogate(where);

        var result = Check(template, StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.Malformed, "$"), Assert.ContainsSingle(result.Findings));
    }

    [TestMethod]
    [DataRow("escaped in a value")]
    [DataRow("raw in a name")]
    public void DemandRefusesAnUnpairedSurrogateWithTheMalformedCode(string where)
    {
        var template = UnpairedSurrogate(where);

        var error = Assert.ThrowsExactly<DomainException>(() => BlueprintFiles.Gate().Demand(template, StorageOnly));

        Assert.AreEqual(TemplateGateCodes.Malformed, error.Code);
    }

    [TestMethod]
    [DataRow("not json", DisplayName = "not JSON")]
    [DataRow("[]", DisplayName = "an array")]
    [DataRow("{ \"resources\": [], \"Resources\": [] }", DisplayName = "the same name twice in another case")]
    [DataRow("{ \"resources\": [], \"resources\": [] }", DisplayName = "the same name twice")]
    [DataRow("{ \"resources\": \"none\" }", DisplayName = "resources neither a list nor an object")]
    [DataRow("{ \"resources\": [ 1 ] }", DisplayName = "a resource that is not an object")]
    [DataRow("{ \"outputs\": [] }", DisplayName = "outputs not an object")]
    [DataRow("{ \"variables\": [] }", DisplayName = "variables not an object")]
    [DataRow("{ \"parameters\": [] }", DisplayName = "parameters not an object")]
    [DataRow("{ \"resources\": [], }", DisplayName = "a trailing comma")]
    [DataRow("{ /* note */ \"resources\": [] }", DisplayName = "a comment")]
    public void ATemplateTheGateCannotReadExactlyIsRefused(string template)
    {
        var result = Check(template, StorageOnly);

        Assert.AreEqual(TemplateGateCodes.Malformed, Assert.ContainsSingle(result.Findings).Code);
    }

    [TestMethod]
    public void ATemplateOverTheSizeLimitIsRefusedUnread()
    {
        var template = Template(Storage, variables: $$"""{ "padding": "{{new string('a', TemplateGate.MaxTemplateLength)}}" }""");

        var result = Check(template, StorageOnly);

        Assert.AreEqual(new TemplateGateFinding(TemplateGateCodes.TooLarge, "$"), Assert.ContainsSingle(result.Findings));
    }

    // A finding is logged and shown; names in a template are author text and may hold anything.
    [TestMethod]
    public void AFindingNamesItsPlaceByPositionNeverByTheTemplatesText()
    {
        var outputs = $$"""{ "harmless": { "type": "string", "value": "x" }, "{{Password("output-name")}}": { "type": "string", "value": "[{{ListKeys}}]" } }""";
        var template = $$"""{ "languageVersion": "2.0", "resources": { "keep": {{Storage}}, "{{Password("symbolic")}}": { "type": "Microsoft.Web/sites", "apiVersion": "2024-11-01", "name": "app" } }, "outputs": {{outputs}} }""";

        var result = Check(template, StorageOnly);

        CollectionAssert.IsSubsetOf(
            new[] { new TemplateGateFinding(TemplateGateCodes.ResourceTypeNotAllowed, "resources[1]"), new TemplateGateFinding(TemplateGateCodes.ListInOutput, "outputs[1]") },
            result.Findings.ToArray());
        Assert.IsTrue(result.Findings.All(finding => PositionPath().IsMatch(finding.Path)), string.Join(", ", result.Findings));
    }

    [TestMethod]
    public void DemandThrowsTheFirstFindingsCodeWithoutTemplateText()
    {
        var template = Template(Storage, """{ "type": "Microsoft.Resources/deploymentScripts", "apiVersion": "2023-08-01", "name": "secretname42" }""");

        var error = Assert.ThrowsExactly<DomainException>(() => BlueprintFiles.Gate().Demand(template, StorageOnly));

        Assert.AreEqual(TemplateGateCodes.DeploymentScript, error.Code);
        Assert.AreEqual(DomainErrorKind.Rule, error.Kind);
        Assert.Contains("resources[1]", error.Message);
        Assert.DoesNotContain("secretname42", error.Message);
    }

    [TestMethod]
    public void DemandLetsACleanTemplateThrough()
    {
        BlueprintFiles.Gate().Demand(Template(Storage), StorageOnly);
    }

    private static TemplateGateResult Check(string template, TemplateAllowList allowList) => BlueprintFiles.Gate().Check(template, allowList);

    private static string[] Codes(TemplateGateResult result) => [.. result.Findings.Select(finding => finding.Code)];

    private static TemplateAllowList ReaderAllowed() =>
        new([.. StorageOnly.Resources, new("Microsoft.Authorization/roleAssignments", "2022-04-01")], [Guid.Parse(Reader)]);

    private static string RoleAssignment(string? roleDefinitionId) =>
        $$"""{ "type": "Microsoft.Authorization/roleAssignments", "apiVersion": "2022-04-01", "name": "[guid('a')]", "properties": { {{(roleDefinitionId is null ? string.Empty : $"\"roleDefinitionId\": \"{roleDefinitionId}\",")}} "principalId": "00000000-0000-0000-0000-000000000001" } }""";

    private static string Output(string value) => $$"""{ "result": { "type": "string", "value": "{{value}}" } }""";

    private static string TypedHeader(string definitions) => $$"""
        "languageVersion": "2.0", "definitions": {{definitions}},
        """;

    private static string UnpairedSurrogate(string where) => where switch
    {
        "escaped in a value" => Template(Storage, variables: """{ "a": "x\uD800y" }"""),
        "escaped in a name" => Template(Storage, variables: """{ "\uDC00": "a" }"""),
        "escaped in a resource type" => Template("""{ "type": "Microsoft.Storage/storageAccounts\uD800", "apiVersion": "2025-06-01", "name": "stfake" }"""),
        "raw in a value" => Template(Storage, variables: "{ \"a\": \"x" + '\uD800' + "y\" }"),
        "raw in a name" => Template(Storage, variables: "{ \"" + '\uDC00' + "\": \"a\" }"),
        _ => throw new ArgumentOutOfRangeException(nameof(where)),
    };

    private static string Template(string resource, string? second = null, string outputs = "{}", string variables = "{}", string parameters = "{}", string header = "") =>
        $$"""
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          {{header}}
          "parameters": {{parameters}},
          "variables": {{variables}},
          "resources": [ {{resource}}{{(second is null ? string.Empty : ", " + second)}} ],
          "outputs": {{outputs}}
        }
        """;

    [GeneratedRegex(@"^(\$|(resources|outputs|parameters|variables)\[\d+\](\.resources\[\d+\])*)$", RegexOptions.CultureInvariant)]
    private static partial Regex PositionPath();
}
