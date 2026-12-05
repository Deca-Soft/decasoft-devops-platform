namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>The SignedIn policy lets roleless accounts through; outside the layout's sign-out form it would undo deny by default.</summary>
[TestClass]
public sealed class PolicyUseTests
{
    private static readonly string[] ProductionFolders = ["src", "hosts"];

    private static readonly string[] AllowedFiles = ["MainLayout.razor", "Program.cs", "AuthorizationPolicies.cs"];

    [TestMethod]
    public void OnlyTheLayoutUsesTheSignedInPolicy()
    {
        var root = UiSources.RepositoryRoot();
        var offenders = ProductionFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.*", SearchOption.AllDirectories))
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains("AuthorizationPolicies.SignedIn", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Where(name => !AllowedFiles.Contains(name, StringComparer.Ordinal))
            .ToArray();

        Assert.IsEmpty(offenders, $"Only the layout's sign-out form may use the SignedIn policy; found in: {string.Join(", ", offenders)}.");
    }
}
