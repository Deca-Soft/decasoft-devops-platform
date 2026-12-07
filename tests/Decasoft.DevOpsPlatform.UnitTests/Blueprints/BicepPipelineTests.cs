namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

[TestClass]
public sealed class BicepPipelineTests
{
    // Without this step a JSON template edited by hand, with its hash and snapshot updated alongside, would merge.
    [TestMethod]
    public void PrCiInstallsThePinnedBicepAndRunsTheRecompile()
    {
        var ci = BlueprintFiles.Pipeline("azure-pipelines.yml");

        Assert.Contains("az bicep install --version \"v$(tr -d '[:space:]' < src/Decasoft.DevOpsPlatform.Domain/Blueprints/Templates/bicep-version.txt)\"", ci);
        Assert.Contains("dotnet test --project tests/Decasoft.DevOpsPlatform.UnitTests -c $(configuration) --no-build --filter \"TestCategory=LocalOnly\"", ci);
        Assert.Contains($"{BlueprintFiles.BicepTestsVariable}: 1", ci);
    }

    [TestMethod]
    public void TheNightlyLeavesTheRecompileToPrCi()
    {
        var nightly = BlueprintFiles.Pipeline("azure-pipelines-nightly.yml");

        Assert.DoesNotContain(BlueprintFiles.BicepTestsVariable, nightly);
        Assert.DoesNotContain("az bicep install", nightly);
    }
}
