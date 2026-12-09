using System.Text;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

[TestClass]
public sealed partial class DeploymentScriptTests
{
    private const string Bundle = "BUNDLE";
    private const string Template = "TEMPLATE";
    private const string Parameters = "PARAMETERS";

    // docs/06 "Script shape" at resource group scope, after the file checks. Every call names its subscription: the CLI's
    // default subscription is shared by every shell of the operator.
    private static readonly string[] ExpectedSteps =
    [
        "az deployment group what-if --subscription 'SUB' --resource-group 'RG' --template-file template.json --parameters @params.json --validation-level ProviderNoRbac",
        "az stack group create --subscription 'SUB' --resource-group 'RG' --name 'STACK' --template-file template.json --parameters @params.json --action-on-unmanage detachAll --deny-settings-mode none",
        "az deployment group what-if --subscription 'SUB' --resource-group 'RG' --template-file template.json --parameters @params.json --validation-level ProviderNoRbac",
    ];

    public static IEnumerable<object[]> Shells => [["bash"], ["pwsh"]];

    [TestMethod]
    public void TheBashScriptRunsTheDocs06StepsAtResourceGroupScope()
    {
        var generated = DeploymentFixture.Generate();

        var steps = AzLines(generated.Bash.Content).Select(line => Placeholders(line, generated)).ToList();

        CollectionAssert.AreEqual(ExpectedSteps, steps);
    }

    // The address list reaches params.json only, as an array; the scripts hold the same steps for every blueprint.
    [TestMethod]
    public void AnAppServiceRequestGetsTheSameStepsWithItsOwnStackAndItsAddressesInTheParametersOnly()
    {
        var prepared = PreparedDeployment.Prepare(
            Blueprints.BlueprintFiles.Gate(),
            DeploymentFixture.Inputs(Blueprints.AppServicePrivateTests.ValidValues()) with { BlueprintKey = "appservice-private" });

        var generated = DeploymentFixture.Generate(prepared);

        CollectionAssert.AreEqual(ExpectedSteps, AzLines(generated.Bash.Content).Select(line => Placeholders(line, generated)).ToList());
        Assert.AreEqual("stack-billing.e7.appservice-private.devopsapp-web", generated.Bundle.StackName.Value);
        Assert.Contains("\"20.42.1.7\"", generated.Parameters.Content);
        Assert.DoesNotContain("20.42.1.7", generated.Bash.Content);
        Assert.DoesNotContain("20.42.1.7", generated.PowerShell.Content);
    }

    // One step list renders both shells; PowerShell only quotes the @ that would otherwise splat.
    [TestMethod]
    public void BothScriptsRunTheSameCommandsInTheSameOrder()
    {
        var generated = DeploymentFixture.Generate(settings: new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyWriteAndDelete, applyToChildScopes: true, [DeploymentFixture.Principal, DeploymentFixture.SecondPrincipal]));

        var bash = AzLines(generated.Bash.Content).ToList();
        var powerShell = AzLines(generated.PowerShell.Content).Select(line => line.Replace("\"@params.json\"", "@params.json", StringComparison.Ordinal)).ToList();

        CollectionAssert.AreEqual(bash, powerShell);
        Assert.EndsWith(
            $"--action-on-unmanage detachAll --deny-settings-mode denyWriteAndDelete --deny-settings-apply-to-child-scopes --deny-settings-excluded-principals '{DeploymentFixture.SecondPrincipal:D} {DeploymentFixture.Principal:D}'",
            bash[1]);
    }

    // Windows PowerShell 5.1 reads a file without a byte order mark as Windows-1252 and would break non-ASCII names.
    [TestMethod]
    public void ThePowerShellScriptHasAByteOrderMarkAndRequiresPowerShellSeven()
    {
        var generated = DeploymentFixture.Generate();

        var bytes = Encoding.UTF8.GetBytes(generated.PowerShell.Content);

        CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.StartsWith("\uFEFF#Requires -Version 7.0\n", generated.PowerShell.Content);
        Assert.DoesNotContain("\uFEFF", generated.Bash.Content);
    }

    [TestMethod]
    [DynamicData(nameof(Shells))]
    public void TheOperatorIsAskedAfterThePreviewAndBeforeTheStack(string shell)
    {
        var script = Script(DeploymentFixture.Generate(), shell);

        var preview = script.IndexOf("az deployment group what-if", StringComparison.Ordinal);
        var prompt = script.IndexOf(shell == "bash" ? "read -r" : "Read-Host", StringComparison.Ordinal);
        var stack = script.IndexOf("az stack group create", StringComparison.Ordinal);

        Assert.IsGreaterThan(0, preview, script);
        Assert.IsGreaterThan(preview, prompt, script);
        Assert.IsGreaterThan(prompt, stack, script);
        Assert.DoesNotContain("--yes", script);
    }

    // storage-private names nothing its stack may delete, so a mode that deletes is refused for it.
    [TestMethod]
    [DataRow(ActionOnUnmanage.DeleteResources)]
    [DataRow(ActionOnUnmanage.DeleteAll)]
    public void AnUnmanageModeThatDeletesIsRefusedBeforeABundleExists(ActionOnUnmanage mode)
    {
        var error = Assert.ThrowsExactly<DomainException>(() => DeploymentFixture.Generate(settings: new StackSettings(mode, DenySettingsMode.None)));

        Assert.AreEqual(DeploymentErrorCodes.UnmanageModeNotPreviewable, error.Code);
        Assert.AreEqual(DomainErrorKind.Rule, error.Kind);
    }

    // az deployment group what-if ignores --action-on-unmanage (docs/08-review C11); the stack what-if reports a firewall rule
    // the new version dropped as Delete (https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks-what-if).
    [TestMethod]
    public void ASqlRequestDeletesDroppedRulesAndShowsTheDeleteWithTheStackWhatIfBeforeAndAfterTheDeploy()
    {
        var prepared = SqlPrepared();

        var generated = DeploymentFixture.Generate(prepared, settings: prepared.Blueprint.StackSettings);

        const string whatIf = "az stack-whatif group create --subscription 'SUB' --resource-group 'RG' --name 'whatif-BUNDLE' --stack-id '/subscriptions/SUB/resourceGroups/RG/providers/Microsoft.Resources/deploymentStacks/STACK' --template-file template.json --parameters @params.json --action-on-unmanage deleteResources --deny-settings-mode none --retention-interval P1D --validation-level ProviderNoRbac";
        string[] expected =
        [
            whatIf,
            "az stack group create --subscription 'SUB' --resource-group 'RG' --name 'STACK' --template-file template.json --parameters @params.json --action-on-unmanage deleteResources --deny-settings-mode none",
            whatIf,
        ];
        CollectionAssert.AreEqual(expected, AzLines(generated.Bash.Content).Select(line => Placeholders(line, generated)).ToList());
        CollectionAssert.AreEqual(expected, AzLines(generated.PowerShell.Content.Replace("\"@params.json\"", "@params.json", StringComparison.Ordinal)).Select(line => Placeholders(line, generated)).ToList());
    }

    [TestMethod]
    public void DeleteAllIsRefusedEvenForABlueprintWhoseStackDeletes()
    {
        var error = Assert.ThrowsExactly<DomainException>(() => DeploymentFixture.Generate(SqlPrepared(), settings: new StackSettings(ActionOnUnmanage.DeleteAll, DenySettingsMode.None)));

        Assert.AreEqual(DeploymentErrorCodes.UnmanageModeNotPreviewable, error.Code);
    }

    private static PreparedDeployment SqlPrepared() => PreparedDeployment.Prepare(
        Blueprints.BlueprintFiles.Gate(),
        DeploymentFixture.Inputs(Blueprints.SqlDatabasePrivateTests.ValidValues()) with { BlueprintKey = "sql-database-private" });

    [TestMethod]
    [DynamicData(nameof(Shells))]
    public void EachScriptChecksBothFilesBeforeTheFirstStep(string shell)
    {
        var generated = DeploymentFixture.Generate();
        var script = Script(generated, shell);

        var templateCheck = script.IndexOf($"template.json {Quoted(generated.Bundle.TemplateSha256)}", StringComparison.Ordinal);
        var parametersCheck = script.IndexOf($"params.json {Quoted(generated.Bundle.ParametersSha256)}", StringComparison.Ordinal);
        var firstStep = script.IndexOf("az deployment group what-if", StringComparison.Ordinal);

        Assert.IsGreaterThan(0, templateCheck, script);
        Assert.IsGreaterThan(templateCheck, parametersCheck, script);
        Assert.IsGreaterThan(parametersCheck, firstStep, script);
    }

    // What varies between two bundles is only ever single-quoted, and every single-quoted text is a GUID, a validated name or a hash.
    [TestMethod]
    [DynamicData(nameof(Shells))]
    public void EveryValueInTheScriptIsAGuidAValidatedNameOrAHash(string shell)
    {
        var first = DeploymentFixture.Generate(settings: new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyDelete, excludedPrincipals: [DeploymentFixture.Principal]));
        var second = DeploymentFixture.Generate(
            DeploymentFixture.Prepare(
                DeploymentFixture.Values(accountName: "stpayroll99", sku: "Standard_ZRS"),
                projectKey: "payroll",
                environmentName: "Prod West (EU)",
                environmentId: 12,
                scope: ResourceGroupScope.Create(Guid.Parse("9a8b7c6d-5e4f-4a3b-8c2d-1e0f9a8b7c6d"), "Grupo_señal.prod-01")),
            settings: new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyDelete, excludedPrincipals: [Guid.Parse("00000000-0000-4000-8000-000000000001"), DeploymentFixture.SecondPrincipal]));
        var firstScript = Script(first, shell);
        var secondScript = Script(second, shell);

        Assert.AreEqual(QuotedText().Replace(firstScript, "''"), QuotedText().Replace(secondScript, "''"));
        Assert.DoesNotContain("Prod West", secondScript);
        foreach (var value in QuotedText().Matches(firstScript).Concat(QuotedText().Matches(secondScript)).Select(match => match.Value[1..^1]))
        {
            Assert.IsTrue(
                value.Split(' ').All(guid => Guid.TryParseExact(guid, "D", out _)) || Sha256Hex().IsMatch(value) || IsStackName(value) || IsResourceGroupName(value),
                $"'{value}' is not GUIDs, a validated name or a hash.");
        }
    }

    // Azure allows these resource group names, but az would read a leading hyphen as an option, and az.cmd on Windows would
    // not receive a parenthesis whole (DeploymentScriptShellTests).
    [TestMethod]
    [DataRow("rg-billing(dev)")]
    [DataRow("rg-billing)")]
    [DataRow("(rg-billing")]
    [DataRow("-rg-billing")]
    [DataRow("--debug")]
    public void AResourceGroupNameAScriptCannotPassWholeIsRefusedBeforeABundleExists(string resourceGroup)
    {
        var scope = ResourceGroupScope.Create(DeploymentFixture.Subscription, resourceGroup);

        var error = Assert.ThrowsExactly<DomainException>(() => DeploymentFixture.Generate(scope: scope));

        Assert.AreEqual(DeploymentErrorCodes.ResourceGroupNotScriptSafe, error.Code);
        Assert.AreEqual(DomainErrorKind.Rule, error.Kind);
    }

    // The stack name is built from the project key, environment ID, blueprint key and instance name; nothing else from the
    // parameters gets in.
    [TestMethod]
    [DynamicData(nameof(Shells))]
    public void ParameterValuesAppearOnlyInTheParametersFile(string shell)
    {
        var generated = DeploymentFixture.Generate();
        var script = Script(generated, shell);
        var withoutStackName = script.Replace(Quoted(generated.Bundle.StackName.Value), "''", StringComparison.Ordinal);

        Assert.DoesNotContain("Standard_LRS", script);
        Assert.DoesNotContain(DeploymentFixture.AccountName, withoutStackName);
        Assert.IsTrue(ParametersArguments().Matches(script).All(match => match.Groups["file"].Value is "@params.json" or "\"@params.json\""), script);
        Assert.Contains("\"stbilling01\"", generated.Parameters.Content);
    }

    [TestMethod]
    public void TheScriptsAreNamedAndUseLineFeedsOnly()
    {
        var generated = DeploymentFixture.Generate();

        Assert.AreEqual(DeploymentScriptGenerator.BashFileName, generated.Bash.Name);
        Assert.AreEqual(DeploymentScriptGenerator.PowerShellFileName, generated.PowerShell.Name);
        Assert.StartsWith("#!/usr/bin/env bash\n", generated.Bash.Content);
        Assert.DoesNotContain("\r", generated.Bash.Content);
        Assert.DoesNotContain("\r", generated.PowerShell.Content);
        Assert.Contains(generated.Bundle.Sha256, generated.Bash.Content);
        Assert.Contains(generated.Bundle.Sha256, generated.PowerShell.Content);
    }

    private static string Script(GeneratedDeployment generated, string shell) => shell == "bash" ? generated.Bash.Content : generated.PowerShell.Content;

    private static IEnumerable<string> AzLines(string script) =>
        script.Split('\n').Where(line => line.StartsWith("az ", StringComparison.Ordinal));

    private static string Placeholders(string line, GeneratedDeployment generated) => line
        .Replace(generated.Bundle.Scope.SubscriptionId.ToString("D"), "SUB", StringComparison.Ordinal)
        .Replace(generated.Bundle.Scope.ResourceGroupName, "RG", StringComparison.Ordinal)
        .Replace(generated.Bundle.StackName.Value, "STACK", StringComparison.Ordinal)
        .Replace(generated.Bundle.Sha256, Bundle, StringComparison.Ordinal)
        .Replace(generated.Bundle.TemplateSha256, Template, StringComparison.Ordinal)
        .Replace(generated.Bundle.ParametersSha256, Parameters, StringComparison.Ordinal);

    private static string Quoted(string value) => $"'{value}'";

    private static bool IsStackName(string value) => value.StartsWith("stack-", StringComparison.Ordinal) && value.Length <= StackName.MaxLength && value["stack-".Length..].Split('.').All(StackName.IsSegment);

    private static bool IsResourceGroupName(string value)
    {
        try
        {
            return ResourceGroupScope.Create(DeploymentFixture.Subscription, value).ResourceGroupName == value;
        }
        catch (DomainException)
        {
            return false;
        }
    }

    [GeneratedRegex("'[^']*'", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedText();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Hex();

    [GeneratedRegex(@"--parameters (?<file>\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex ParametersArguments();
}
