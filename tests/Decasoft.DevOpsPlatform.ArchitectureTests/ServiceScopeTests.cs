using System.Text.RegularExpressions;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A scope opened anywhere else runs without the circuit's user, or holds a DbContext for a circuit's lifetime
/// (docs/17, "Dependency injection"). Reads the source, so a scope opened through IServiceProvider counts too.
/// </summary>
[TestClass]
public sealed partial class ServiceScopeTests
{
    private static readonly string[] ProductionFolders = ["src", "hosts"];

    private static readonly string[] AllowedFiles =
    [
        Path.Combine("hosts", "Decasoft.DevOpsPlatform.Hosts.Web", "ScopedOperationRunner.cs"),
        Path.Combine("hosts", "Decasoft.DevOpsPlatform.Hosts.Web", "BackgroundOperationRunner.cs"),
        // The Agents host's worker: one scope per claim and its turn (docs/23 §8 "HTTP clients").
        Path.Combine("hosts", "Decasoft.DevOpsPlatform.Hosts.Agents", "AgentWorker.cs"),
    ];

    [TestMethod]
    public void OnlyTheOperationRunnersAndTheAgentsWorkerOpenScopes()
    {
        var root = RepositoryRoot();
        var offenders = ProductionFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.*", SearchOption.AllDirectories))
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal))
            .Where(file => !IsBuildOutput(file))
            .Where(file => ScopeUse().IsMatch(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(root, file))
            .Where(file => !AllowedFiles.Contains(file, StringComparer.OrdinalIgnoreCase))
            .ToArray();

        Assert.IsEmpty(offenders, $"Only the two operation runners and the Agents host's worker may open DI scopes; found in: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    public void TheAllowedRunnersExist()
    {
        var root = RepositoryRoot();

        foreach (var file in AllowedFiles)
        {
            Assert.IsTrue(ScopeUse().IsMatch(File.ReadAllText(Path.Combine(root, file))), $"{file} no longer opens scopes: update the allowed list.");
        }
    }

    [GeneratedRegex(@"\bIServiceScopeFactory\b|\bCreate(Async)?Scope\s*\(|\bOwningComponentBase\b")]
    private static partial Regex ScopeUse();

    private static bool IsBuildOutput(string file)
    {
        var separator = Path.DirectorySeparatorChar;
        return file.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
            || file.Contains($"{separator}bin{separator}", StringComparison.Ordinal);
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
