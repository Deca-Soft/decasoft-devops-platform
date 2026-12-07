using System.Globalization;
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

    public static IEnumerable<object?[]> Refusals =>
    [
        [ScriptShells.Bash, "no\n"], [ScriptShells.PowerShell, "no\n"],
        [ScriptShells.Bash, "Deploy\n"], [ScriptShells.PowerShell, "Deploy\n"],
        [ScriptShells.Bash, "deploy it\n"], [ScriptShells.PowerShell, "deploy it\n"],
        [ScriptShells.Bash, "deploy \n"], [ScriptShells.PowerShell, "deploy \n"],
        [ScriptShells.Bash, " deploy\n"], [ScriptShells.PowerShell, " deploy\n"],
        [ScriptShells.Bash, "deploy\t\n"], [ScriptShells.PowerShell, "deploy\t\n"],
        [ScriptShells.Bash, "deploy\r\n"], [ScriptShells.PowerShell, "deploy\r\n"],
        [ScriptShells.Bash, "\uFEFFdeploy\n"], [ScriptShells.PowerShell, "\uFEFFdeploy\n"],
        [ScriptShells.Bash, "deploy\0\n"], [ScriptShells.PowerShell, "deploy\0\n"],
        [ScriptShells.Bash, "de\u00ADploy\n"], [ScriptShells.PowerShell, "de\u00ADploy\n"],
        [ScriptShells.Bash, null], [ScriptShells.PowerShell, null],
    ];

    [TestMethod]
    [DynamicData(nameof(Shells))]
    public async Task TheGeneratedScriptParses(string shell)
    {
        using var folder = new TemporaryFolder();
        var generated = DeploymentFixture.Generate(settings: new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyWriteAndDelete, applyToChildScopes: true, [DeploymentFixture.Principal, DeploymentFixture.SecondPrincipal]));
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
    public async Task AnUntouchedBundleConfirmedWithDeployRunsEveryStepInOrder(string shell)
    {
        using var folder = new TemporaryFolder();
        var generated = DeploymentFixture.Generate();
        folder.Write(generated, shell);
        var subscription = DeploymentFixture.Subscription.ToString("D");
        string[] whatIf =
        [
            "deployment", "group", "what-if", "--subscription", subscription, "--resource-group", "rg-billing-dev", "--template-file", "template.json",
            "--parameters", "@params.json", "--validation-level", "ProviderNoRbac",
        ];
        string[] stackCreate =
        [
            "stack", "group", "create", "--subscription", subscription, "--resource-group", "rg-billing-dev", "--name", generated.Bundle.StackName.Value,
            "--template-file", "template.json", "--parameters", "@params.json", "--action-on-unmanage", "detachAll", "--deny-settings-mode", "none",
        ];

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken, "deploy\n");

        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);
        Assert.HasCount(3, run.AzCalls, run.Output + run.Error);
        CollectionAssert.AreEqual(whatIf, run.AzCalls[0].ToArray());
        CollectionAssert.AreEqual(stackCreate, run.AzCalls[1].ToArray());
        CollectionAssert.AreEqual(whatIf, run.AzCalls[2].ToArray());
    }

    // The operator reads the preview first; any answer but "deploy", or none, leaves Azure as it was.
    [TestMethod]
    [DynamicData(nameof(Refusals))]
    public async Task AnyAnswerButDeployStopsAfterThePreviewHavingChangedNothing(string shell, string? answer)
    {
        using var folder = new TemporaryFolder();
        folder.Write(DeploymentFixture.Generate(), shell);

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken, answer);

        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);
        Assert.HasCount(1, run.AzCalls, run.Output + run.Error);
        Assert.AreEqual("deployment group what-if", string.Join(" ", run.AzCalls[0].Take(3)));
        Assert.IsFalse(run.AzCalls.Any(call => call[0] == "stack"), "The stack was created without the operator typing deploy.");
    }

    // Without it, a code page that turned U+FEFF into "?" on its way to pwsh would let the refusal rows pass untested.
    [TestMethod]
    [DataRow("\uFEFFdeploy\n")]
    [DataRow("de\u00ADploy\n")]
    public async Task AnInvisibleCharacterReachesThePowerShellComparisonUnchanged(string answer)
    {
        using var folder = new TemporaryFolder();
        var generated = DeploymentFixture.Generate();
        folder.Write(generated, ScriptShells.PowerShell);
        const string comparison = "if (-not [string]::Equals($answer, \"deploy\", [System.StringComparison]::Ordinal)) {";
        Assert.Contains(comparison, generated.PowerShell.Content);
        folder.Replace(
            DeploymentScriptGenerator.PowerShellFileName,
            generated.PowerShell.Content.Replace(comparison, "$codes = @($answer.ToCharArray() | ForEach-Object { ([int]$_).ToString(\"X4\") })\naz @codes\nexit 0\n" + comparison, StringComparison.Ordinal));

        var run = await ScriptShells.RunWithFakeAzAsync(ScriptShells.PowerShell, folder.Path, TestContext.CancellationToken, answer);

        Assert.HasCount(2, run.AzCalls, run.Output + run.Error);
        CollectionAssert.AreEqual(answer.TrimEnd('\n').Select(character => ((int)character).ToString("X4", CultureInfo.InvariantCulture)).ToArray(), run.AzCalls[1].ToArray());
    }

    [TestMethod]
    [DynamicData(nameof(Shells))]
    public async Task AParametersFileChangedAfterGenerationStopsTheScriptBeforeStepOne(string shell)
    {
        using var folder = new TemporaryFolder();
        var generated = DeploymentFixture.Generate();
        folder.Write(generated, shell);
        folder.Replace(PreparedDeployment.ParametersFileName, generated.Parameters.Content.Replace("stbilling01", "stbilling02", StringComparison.Ordinal));

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken, "deploy\n");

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

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken, "deploy\n");

        AssertStoppedBeforeStepOne(run, PreparedDeployment.TemplateFileName);
    }

    [TestMethod]
    [DynamicData(nameof(Shells))]
    public async Task AMissingParametersFileStopsTheScriptBeforeStepOne(string shell)
    {
        using var folder = new TemporaryFolder();
        folder.Write(DeploymentFixture.Generate(), shell);
        File.Delete(System.IO.Path.Combine(folder.Path, PreparedDeployment.ParametersFileName));

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken, "deploy\n");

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

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken, "deploy\n");

        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);
        Assert.IsFalse(File.Exists(System.IO.Path.Combine(folder.Path, "pwned")), "A hostile value ran as a command.");
        Assert.HasCount(3, run.AzCalls, run.Output + run.Error);
        Assert.AreEqual(input.SubscriptionId, run.AzCalls[0][4]);
        Assert.AreEqual(input.ResourceGroup, run.AzCalls[0][6]);
        Assert.AreEqual(input.SubscriptionId, run.AzCalls[1][4]);
        Assert.AreEqual(input.ResourceGroup, run.AzCalls[1][6]);
        Assert.AreEqual(input.StackName, run.AzCalls[1][8]);
        CollectionAssert.AreEqual(
            new[] { string.Join(' ', input.ExcludedPrincipals) },
            run.AzCalls[1].SkipWhile(argument => argument != "--deny-settings-excluded-principals").Skip(1).ToArray());
    }

    // az takes the excluded principals as one value split on spaces (docs/06).
    [TestMethod]
    [DynamicData(nameof(Shells))]
    public async Task TheExcludedPrincipalsReachAzAsOneValue(string shell)
    {
        using var folder = new TemporaryFolder();
        folder.Write(DeploymentFixture.Generate(settings: new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyDelete, excludedPrincipals: [DeploymentFixture.Principal, DeploymentFixture.SecondPrincipal])), shell);

        var run = await ScriptShells.RunWithFakeAzAsync(shell, folder.Path, TestContext.CancellationToken, "deploy\n");

        Assert.HasCount(3, run.AzCalls, run.Output + run.Error);
        CollectionAssert.AreEqual(
            new[] { "--deny-settings-excluded-principals", $"{DeploymentFixture.SecondPrincipal:D} {DeploymentFixture.Principal:D}" },
            run.AzCalls[1].TakeLast(2).ToArray());
    }

    // On Windows az is az.cmd, and cmd.exe reads its arguments again inside a parenthesised block.
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public async Task EveryValueTheGeneratorAllowsReachesAzCmdWhole()
    {
        using var folder = new TemporaryFolder();
        var scope = ResourceGroupScope.Create(DeploymentFixture.Subscription, "Grupo_señal.prod-01");
        var generated = DeploymentFixture.Generate(scope: scope, settings: new StackSettings(ActionOnUnmanage.DetachAll, DenySettingsMode.DenyDelete, excludedPrincipals: [DeploymentFixture.Principal, DeploymentFixture.SecondPrincipal]));
        folder.Write(generated, ScriptShells.PowerShell);

        var run = await ScriptShells.RunWithFakeAzCmdAsync(folder.Path, "deploy\n", TestContext.CancellationToken);

        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);
        Assert.HasCount(3, run.AzCalls, run.Output + run.Error);
        Assert.AreEqual(DeploymentFixture.Subscription.ToString("D"), run.AzCalls[0][4]);
        Assert.AreEqual(scope.ResourceGroupName, run.AzCalls[0][6]);
        Assert.AreEqual("@params.json", run.AzCalls[0][10]);
        Assert.AreEqual(scope.ResourceGroupName, run.AzCalls[1][6]);
        Assert.AreEqual(generated.Bundle.StackName.Value, run.AzCalls[1][8]);
        Assert.AreEqual($"{DeploymentFixture.SecondPrincipal:D} {DeploymentFixture.Principal:D}", run.AzCalls[1][^1]);
    }

    // Why the generator refuses parentheses in a resource group name: cmd.exe ends az.cmd's block at the value's ")".
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public async Task AResourceGroupNameWithParenthesesNeverReachesAzCmdWhole()
    {
        using var plain = new TemporaryFolder();
        using var parenthesised = new TemporaryFolder();

        var control = await RunThroughAzCmdAsync(plain, "rg-billing-dev");
        var run = await RunThroughAzCmdAsync(parenthesised, "rg-billing(dev)");

        Assert.HasCount(3, control.AzCalls, "The same script with a plain name reaches the recorder: " + control.Output + control.Error);
        Assert.AreNotEqual(0, run.ExitCode);
        Assert.IsFalse(run.AzCalls.SelectMany(call => call).Any(argument => argument.Contains("rg-billing", StringComparison.Ordinal)));
    }

    // Windows PowerShell 5.1 reads a file without a byte order mark as Windows-1252, where some UTF-8 bytes are quotes or spaces.
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    [DataRow("rgĒxĒ")]
    [DataRow("rg-főnök")]
    public async Task WindowsPowerShellReadsANonAsciiResourceGroupNameWhole(string resourceGroup)
    {
        using var folder = new TemporaryFolder();
        var generated = DeploymentFixture.Generate(scope: ResourceGroupScope.Create(DeploymentFixture.Subscription, resourceGroup));
        folder.Write(generated, ScriptShells.PowerShell);
        folder.Replace(DeploymentScriptGenerator.PowerShellFileName, WithoutVersionRequirement(generated.PowerShell.Content));

        var run = await ScriptShells.RunInWindowsPowerShellAsync(folder.Path, "deploy\n", TestContext.CancellationToken);
        var groups = run.AzCalls.Where(call => call.Contains("--resource-group")).Select(call => call.SkipWhile(argument => argument != "--resource-group").ElementAt(1)).ToList();

        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);
        Assert.HasCount(3, groups, run.Output + run.Error);
        Assert.IsTrue(groups.All(group => group == resourceGroup), string.Join(" | ", groups));
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public async Task WindowsPowerShellRefusesToRunTheScriptAtAll()
    {
        using var folder = new TemporaryFolder();
        folder.Write(DeploymentFixture.Generate(), ScriptShells.PowerShell);

        var run = await ScriptShells.RunInWindowsPowerShellAsync(folder.Path, "deploy\n", TestContext.CancellationToken);

        Assert.AreNotEqual(0, run.ExitCode);
        Assert.Contains("ScriptRequiresUnmatchedPSVersion", run.Error, run.Output + run.Error);
        Assert.DoesNotContain("Approval bundle", run.Output, run.Output + run.Error);
        Assert.IsEmpty(run.AzCalls, run.Output + run.Error);
    }

    private async Task<ScriptShells.Run> RunThroughAzCmdAsync(TemporaryFolder folder, string resourceGroup)
    {
        var generated = DeploymentFixture.Generate();
        folder.Write(generated, ScriptShells.PowerShell);
        var input = new DeploymentScriptGenerator.ScriptInput(
            generated.Bundle.Sha256,
            generated.Bundle.TemplateSha256,
            generated.Bundle.ParametersSha256,
            DeploymentFixture.Subscription.ToString("D"),
            resourceGroup,
            generated.Bundle.StackName.Value,
            ActionOnUnmanage.DetachAll,
            DenySettingsMode.None,
            ApplyToChildScopes: false,
            ExcludedPrincipals: []);
        folder.Replace(DeploymentScriptGenerator.PowerShellFileName, DeploymentScriptGenerator.RenderPowerShell(input));
        return await ScriptShells.RunWithFakeAzCmdAsync(folder.Path, "deploy\n", TestContext.CancellationToken);
    }

    // Only to show what the byte order mark alone does: the real script never runs in 5.1 (WindowsPowerShellRefusesToRunTheScriptAtAll).
    private static string WithoutVersionRequirement(string script) => script.Replace("#Requires -Version 7.0\n", string.Empty, StringComparison.Ordinal);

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
