namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// The background runner runs with no user and no session check: a page or component using it would act after its
/// session ended and outside every role check.
/// </summary>
[TestClass]
public sealed class BackgroundRunnerTests
{
    [TestMethod]
    public void TheWebUiNeverUsesTheBackgroundRunner()
    {
        var folder = Path.Combine(RepositoryRoot(), "src", "Decasoft.DevOpsPlatform.Web.UI");
        var offenders = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains("IBackgroundOperationRunner", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.IsEmpty(offenders, $"Pages and components run operations through IOperationRunner only; found in: {string.Join(", ", offenders)}.");
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Decasoft.DevOpsPlatform.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (the .slnx file) not found.");
    }
}
