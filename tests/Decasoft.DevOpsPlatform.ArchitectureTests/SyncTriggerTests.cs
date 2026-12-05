namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>The sync trigger checks no role: a page reaching it directly would let any user start a scan.</summary>
[TestClass]
public sealed class SyncTriggerTests
{
    [TestMethod]
    public void TheWebUiNeverUsesTheSyncTrigger()
    {
        var folder = Path.Combine(RepositoryRoot(), "src", "Decasoft.DevOpsPlatform.Web.UI");
        var offenders = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains("IInventorySyncTrigger", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.IsEmpty(offenders, $"Pages request a scan through InventoryScanRequests only; found in: {string.Join(", ", offenders)}.");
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
