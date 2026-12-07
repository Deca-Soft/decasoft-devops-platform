using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

internal static class BlueprintFiles
{
    public const string BicepTestsVariable = "DEVOPSAPP_BICEP_TESTS";

    public static string TemplatesFolder { get; } =
        Path.Combine(RepositoryRoot(), "src", "Decasoft.DevOpsPlatform.Domain", "Blueprints", "Templates");

    public static string ReviewedFolder { get; } =
        Path.Combine(RepositoryRoot(), "tests", "Decasoft.DevOpsPlatform.UnitTests", "Blueprints", "Reviewed");

    public static string Pipeline(string fileName) => File.ReadAllText(Path.Combine(RepositoryRoot(), fileName));

    public static string PinnedBicepVersion { get; } = File.ReadAllText(Path.Combine(TemplatesFolder, "bicep-version.txt")).Trim();

    public static TemplateGate Gate() => new(new SecretScanner(CanarySet.None, new FakeTimeProvider()));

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
