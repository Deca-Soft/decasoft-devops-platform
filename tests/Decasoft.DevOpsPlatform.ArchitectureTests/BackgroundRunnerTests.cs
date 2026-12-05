namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// The background runner runs with no user and no session check: a page or component using it would act after its
/// session ended and outside every role check.
/// </summary>
[TestClass]
public sealed class BackgroundRunnerTests
{
    [TestMethod]
    public void NoPageOrComponentUsesTheBackgroundRunner()
    {
        var offenders = UiSources.Files()
            .Where(file => File.ReadAllText(file).Contains("IBackgroundOperationRunner", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.IsEmpty(offenders, $"Pages and components run operations through IOperationRunner only; found in: {string.Join(", ", offenders)}.");
    }
}
