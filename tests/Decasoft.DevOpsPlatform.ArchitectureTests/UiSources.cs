namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>The C# and Razor sources of everything a circuit renders: the Web.UI pages and the host's own components.</summary>
internal static class UiSources
{
    public static readonly string[] Folders =
    [
        Path.Combine("src", "Decasoft.DevOpsPlatform.Web.UI"),
        Path.Combine("hosts", "Decasoft.DevOpsPlatform.Hosts.Web", "Components"),
    ];

    public static IReadOnlyList<string> Files()
    {
        var root = RepositoryRoot();
        var files = Folders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.*", SearchOption.AllDirectories))
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal))
            .Where(file => !IsBuildOutput(file))
            .ToList();
        Assert.IsTrue(files.Any(file => file.EndsWith("Inventory.razor", StringComparison.Ordinal)), "The UI sources were not found.");
        Assert.IsTrue(files.Any(file => file.EndsWith("MainLayout.razor", StringComparison.Ordinal)), "The host's components were not found.");
        return files;
    }

    public static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Decasoft.DevOpsPlatform.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (the .slnx file) not found.");
    }

    private static bool IsBuildOutput(string file)
    {
        var separator = Path.DirectorySeparatorChar;
        return file.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
            || file.Contains($"{separator}bin{separator}", StringComparison.Ordinal);
    }
}
