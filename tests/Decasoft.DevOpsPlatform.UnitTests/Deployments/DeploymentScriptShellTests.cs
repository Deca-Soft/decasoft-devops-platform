using System.Text;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

/// <summary>
/// Parses and runs the generated scripts in real bash and pwsh. Azure is never reached: PATH holds a fake <c>az</c> that
/// only records its arguments, and nothing else named az.
/// </summary>
[TestClass]
public sealed class DeploymentScriptShellTests
{
    // Each would run a command or end the quoted value if a shell read it as code instead of one argument.
    private static readonly string[] Hostile =
    [
        "x'; touch pwned; echo '",
        "$(touch pwned)",
        "`touch pwned`",
        "\"; touch pwned; \"",
        "a\ntouch pwned\nb",
        "‘; New-Item pwned; ’",
        "$(New-Item pwned)",
        "x'' ; New-Item pwned ; ''",
        "& touch pwned",
        "${env:PATH} $HOME \\",
    ];

    public static IEnumerable<object[]> Shells => [[ScriptShells.Bash], [ScriptShells.PowerShell]];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DynamicData(nameof(Shells))]
    public async Task TheGeneratedScriptParses(string shell)
    {
        using var folder = new TemporaryFolder();
        var generated = DeploymentFixture.Generate(settings: new StackSettings(ActionOnUnmanage.DeleteAll, DenySettingsMode.DenyWriteAndDelete, applyToChildScopes: true, [DeploymentFixture.Principal]));
        var script = folder.Write(generated, shell);

        var run = await ScriptShells.ParseAsync(shell, script, TestContext.CancellationToken);

        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);
    }

    [TestMethod]
    [DynamicData(nameof(Shells))]
    public async Task AScriptRenderedFromHostileValuesStillParses(string shell)
    {
        using var folder = new TemporaryFolder();
        var script = folder.Write(shell == ScriptShells.Bash ? DeploymentScriptGenerator.RenderBash(HostileInput("0", "0")) : DeploymentScriptGenerator.RenderPowerShell(HostileInput("0", "0")), shell);

        var run = await ScriptShells.ParseAsync(shell, script, TestContext.CancellationToken);

        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);
    }

    // The positive control: without it a fake az that is never found would make every refusal test pass.
    [TestMethod]
    [DynamicData(nameof(Shells))]
    public async Task AnUntouchedBundleRunsEveryStepInOrder(string shell)
    {
        using var folder = new TemporaryFolder();
        var generated = DeploymentFixture.Generate();
        folder.Write(generated, shell);
        var subscription = DeploymentFixture.Subscription.ToString("D");
        string[] accountSet = ["account", "set", "--subscription", subscription];
        string[] stackCreate =
        [
            "stack", "group", "create", "--name", "stack-billing-e7-stbilling01", "--resource-group", "rg-billing-dev", "--template-file", "template.json",
            "--parameters", "@params.json", "--action-on-unmanage", "detachAll", "--deny-settings-mode", "none", "--yes",
        ];
        string[] whatIf = ["deployment", "group", "what-if", "--resource-group", "rg-billing-dev", "--template-file", "template.json", "--parameters", "@params.json", "--validation-level", "ProviderNoRbac"];

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken);

        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);
        Assert.HasCount(4, run.AzCalls, run.Output + run.Error);
        CollectionAssert.AreEqual(accountSet, run.AzCalls[0].ToArray());
        CollectionAssert.AreEqual(whatIf, run.AzCalls[1].ToArray());
        CollectionAssert.AreEqual(stackCreate, run.AzCalls[2].ToArray());
        CollectionAssert.AreEqual(whatIf, run.AzCalls[3].ToArray());
    }

    [TestMethod]
    [DynamicData(nameof(Shells))]
    public async Task AParametersFileChangedAfterGenerationStopsTheScriptBeforeStepOne(string shell)
    {
        using var folder = new TemporaryFolder();
        var generated = DeploymentFixture.Generate();
        folder.Write(generated, shell);
        folder.Replace(PreparedDeployment.ParametersFileName, generated.Parameters.Content.Replace("stbilling01", "stbilling02", StringComparison.Ordinal));

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken);

        AssertStoppedBeforeStepOne(run, PreparedDeployment.ParametersFileName);
    }

    [TestMethod]
    [DynamicData(nameof(Shells))]
    public async Task ATemplateFileChangedAfterGenerationStopsTheScriptBeforeStepOne(string shell)
    {
        using var folder = new TemporaryFolder();
        var generated = DeploymentFixture.Generate();
        folder.Write(generated, shell);
        folder.Replace(PreparedDeployment.TemplateFileName, generated.Template.Content.Replace("\"Disabled\"", "\"Enabled\"", StringComparison.Ordinal));

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken);

        AssertStoppedBeforeStepOne(run, PreparedDeployment.TemplateFileName);
    }

    [TestMethod]
    [DynamicData(nameof(Shells))]
    public async Task AMissingParametersFileStopsTheScriptBeforeStepOne(string shell)
    {
        using var folder = new TemporaryFolder();
        folder.Write(DeploymentFixture.Generate(), shell);
        File.Delete(System.IO.Path.Combine(folder.Path, PreparedDeployment.ParametersFileName));

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken);

        AssertStoppedBeforeStepOne(run, PreparedDeployment.ParametersFileName);
    }

    // Validation keeps these out of real bundles; the quoting must hold anyway, so they reach az as one argument each.
    [TestMethod]
    [DynamicData(nameof(Shells))]
    public async Task HostileValuesReachAzAsPlainArgumentsAndRunNothing(string shell)
    {
        using var folder = new TemporaryFolder();
        var generated = DeploymentFixture.Generate();
        folder.Write(generated, shell);
        var input = HostileInput(generated.Bundle.TemplateSha256, generated.Bundle.ParametersSha256);
        folder.Replace(
            shell == ScriptShells.Bash ? DeploymentScriptGenerator.BashFileName : DeploymentScriptGenerator.PowerShellFileName,
            shell == ScriptShells.Bash ? DeploymentScriptGenerator.RenderBash(input) : DeploymentScriptGenerator.RenderPowerShell(input));

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken);

        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);
        Assert.IsFalse(File.Exists(System.IO.Path.Combine(folder.Path, "pwned")), "A hostile value ran as a command.");
        Assert.HasCount(4, run.AzCalls, run.Output + run.Error);
        Assert.AreEqual(input.SubscriptionId, run.AzCalls[0][3]);
        Assert.AreEqual(input.ResourceGroup, run.AzCalls[1][4]);
        Assert.AreEqual(input.StackName, run.AzCalls[2][4]);
        Assert.AreEqual(input.ResourceGroup, run.AzCalls[2][6]);
        CollectionAssert.AreEqual(input.ExcludedPrincipals.ToArray(), run.AzCalls[2].SkipWhile(argument => argument != "--deny-settings-excluded-principals").Skip(1).SkipLast(1).ToArray());
    }

    // On Windows az is az.cmd, and cmd.exe reads its arguments again inside a parenthesised block.
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public async Task EveryValueTheGeneratorAllowsReachesAzCmdWhole()
    {
        using var folder = new TemporaryFolder();
        var scope = ResourceGroupScope.Create(DeploymentFixture.Subscription, "Grupo_señal.prod-01");
        var generated = DeploymentFixture.Generate(scope: scope, settings: new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyDelete, excludedPrincipals: [DeploymentFixture.Principal]));
        folder.Write(generated, ScriptShells.PowerShell);

        var run = await ScriptShells.RunWithFakeAzCmdAsync(folder.Path, TestContext.CancellationToken);

        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);
        Assert.HasCount(4, run.AzCalls, run.Output + run.Error);
        Assert.AreEqual(DeploymentFixture.Subscription.ToString("D"), run.AzCalls[0][3]);
        Assert.AreEqual(scope.ResourceGroupName, run.AzCalls[1][4]);
        Assert.AreEqual("@params.json", run.AzCalls[1][8]);
        Assert.AreEqual(generated.Bundle.StackName.Value, run.AzCalls[2][4]);
        Assert.AreEqual(scope.ResourceGroupName, run.AzCalls[2][6]);
        Assert.Contains(DeploymentFixture.Principal.ToString("D"), run.AzCalls[2]);
    }

    // Why the generator refuses parentheses in a resource group name: cmd.exe ends az.cmd's block at the value's ")".
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public async Task AResourceGroupNameWithParenthesesNeverReachesAzCmdWhole()
    {
        using var folder = new TemporaryFolder();
        var generated = DeploymentFixture.Generate();
        folder.Write(generated, ScriptShells.PowerShell);
        var input = new DeploymentScriptGenerator.ScriptInput(
            generated.Bundle.Sha256,
            generated.Bundle.TemplateSha256,
            generated.Bundle.ParametersSha256,
            DeploymentFixture.Subscription.ToString("D"),
            "rg-billing(dev)",
            generated.Bundle.StackName.Value,
            ActionOnUnmanage.DetachAll,
            DenySettingsMode.None,
            ApplyToChildScopes: false,
            ExcludedPrincipals: []);
        folder.Replace(DeploymentScriptGenerator.PowerShellFileName, DeploymentScriptGenerator.RenderPowerShell(input));

        var run = await ScriptShells.RunWithFakeAzCmdAsync(folder.Path, TestContext.CancellationToken);

        Assert.AreNotEqual(0, run.ExitCode);
        Assert.HasCount(1, run.AzCalls, "Step 1 holds no parentheses, so it reaches the recorder: " + run.Output + run.Error);
        Assert.IsFalse(run.AzCalls.SelectMany(call => call).Any(argument => argument.Contains("rg-billing", StringComparison.Ordinal)));
    }

    private static void AssertStoppedBeforeStepOne(ScriptShells.Run run, string fileName)
    {
        Assert.AreNotEqual(0, run.ExitCode);
        Assert.Contains(fileName, run.Error);
        Assert.IsEmpty(run.AzCalls, "az was called after a file check failed.");
    }

    private static DeploymentScriptGenerator.ScriptInput HostileInput(string templateSha256, string parametersSha256) => new(
        BundleSha256: Hostile[9],
        TemplateSha256: templateSha256,
        ParametersSha256: parametersSha256,
        SubscriptionId: Hostile[0],
        ResourceGroup: Hostile[1] + Hostile[2] + Hostile[3],
        StackName: Hostile[4] + Hostile[5],
        ActionOnUnmanage.DetachAll,
        DenySettingsMode.DenyWriteAndDelete,
        ApplyToChildScopes: false,
        ExcludedPrincipals: [Hostile[6], Hostile[7], Hostile[8]]);

    private sealed class TemporaryFolder : IDisposable
    {
        public TemporaryFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "devopsapp-script-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(GeneratedDeployment generated, string shell)
        {
            Replace(generated.Template.Name, generated.Template.Content);
            Replace(generated.Parameters.Name, generated.Parameters.Content);
            var script = shell == ScriptShells.Bash ? generated.Bash : generated.PowerShell;
            return Replace(script.Name, script.Content);
        }

        public string Write(string script, string shell) =>
            Replace(shell == ScriptShells.Bash ? DeploymentScriptGenerator.BashFileName : DeploymentScriptGenerator.PowerShellFileName, script);

        public string Replace(string name, string content)
        {
            var file = System.IO.Path.Combine(Path, name);
            File.WriteAllBytes(file, Encoding.UTF8.GetBytes(content));
            return file;
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
