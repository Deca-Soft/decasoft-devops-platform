using System.Diagnostics;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.IntegrationTests;

namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

/// <summary>Needs the pinned Bicep CLI where <c>az bicep install --version v&lt;pinned&gt;</c> puts it; PR CI and the nightly install it.</summary>
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(BlueprintFiles.BicepTestsVariable)]
public sealed class BicepRecompileTests
{
    public TestContext TestContext { get; set; } = null!;

    public static IEnumerable<object[]> Blueprints => BlueprintRegistry.All.Select(blueprint => new object[] { blueprint.Key, blueprint.Version });

    [TestInitialize]
    public void RequireTheOptIn()
    {
        if (Environment.GetEnvironmentVariable(BlueprintFiles.BicepTestsVariable) != "1")
        {
            Assert.Inconclusive($"Bicep recompile tests are off. Set {BlueprintFiles.BicepTestsVariable}=1 to run them locally.");
        }
    }

    [TestMethod]
    public async Task TheInstalledBicepIsThePinnedVersion()
    {
        var run = await RunBicepAsync(["--version"]);

        Assert.AreEqual(0, run.ExitCode, run.Error);
        Assert.Contains($"Bicep CLI version {BlueprintFiles.PinnedBicepVersion} ", run.Text, $"Install it with: az bicep install --version v{BlueprintFiles.PinnedBicepVersion}");
    }

    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public async Task EachBlueprintRecompilesToItsEmbeddedJsonByteForByte(string key, int version)
    {
        var blueprint = BlueprintRegistry.Find(key, version)!;
        var source = Path.Combine(BlueprintFiles.TemplatesFolder, blueprint.BicepResourceName["Blueprints/".Length..]);

        var run = await RunBicepAsync(["build", source, "--stdout"]);

        Assert.AreEqual(0, run.ExitCode, run.Error);
        Assert.AreEqual(string.Empty, run.Error, "A warning from the pinned compiler is a change to look at.");
        CollectionAssert.AreEqual(Blueprint.ReadResource(blueprint.TemplateResourceName), run.Output);
    }

    private async Task<(int ExitCode, byte[] Output, string Text, string Error)> RunBicepAsync(string[] arguments)
    {
        var cancellationToken = TestContext.CancellationToken;
        var start = new ProcessStartInfo(BicepPath())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Bicep did not start.");
        using var output = new MemoryStream();
        var copying = process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
        var error = await process.StandardError.ReadToEndAsync(cancellationToken);
        await copying;
        await process.WaitForExitAsync(cancellationToken);
        var bytes = output.ToArray();
        return (process.ExitCode, bytes, System.Text.Encoding.UTF8.GetString(bytes), error);
    }

    private static string BicepPath()
    {
        var configured = Environment.GetEnvironmentVariable("AZURE_CONFIG_DIR");
        var azureFolder = string.IsNullOrEmpty(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".azure")
            : configured;
        var path = Path.Combine(azureFolder, "bin", OperatingSystem.IsWindows() ? "bicep.exe" : "bicep");
        Assert.IsTrue(File.Exists(path), $"No Bicep CLI at {path}. Install it with: az bicep install --version v{BlueprintFiles.PinnedBicepVersion}");
        return path;
    }
}
