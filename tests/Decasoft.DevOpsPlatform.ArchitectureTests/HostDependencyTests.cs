using System.Text.Json;
using System.Xml.Linq;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

// The deps.json of a built host lists every library it loads, however indirectly it was referenced.
[TestClass]
public sealed class HostDependencyTests
{
    private static readonly string[] ProductionFolders = ["src", "hosts"];
    private static readonly string[] TestPackageNameParts = ["Tests", ".Testing", "TestHost", "TestPlatform", ".Test.Sdk"];
    private static readonly string[] TestPackagePrefixes =
        ["MSTest", "Microsoft.Testing.", "Microsoft.Playwright", "Moq", "NSubstitute", "FakeItEasy", "xunit", "NUnit", "coverlet"];

    [TestMethod]
    public void NoHostThatShipsLoadsATestOrToolAssemblyEvenIndirectly()
    {
        var root = RepositoryRoot();
        var productionProjects = ProductionFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.csproj", SearchOption.AllDirectories))
            .ToArray();
        var productionNames = productionProjects.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hosts = productionProjects.Where(ShipsAsAnApp).Select(Path.GetFileNameWithoutExtension).ToArray();
        Assert.IsNotEmpty(hosts);

        var offenders = new List<string>();
        foreach (var host in hosts)
        {
            var depsFile = Path.Combine(AppContext.BaseDirectory, host + ".deps.json");
            if (!File.Exists(depsFile))
            {
                offenders.Add($"{host}: no {host}.deps.json next to this test; reference the host from ArchitectureTests so its dependencies are checked.");
                continue;
            }

            using var deps = JsonDocument.Parse(File.ReadAllText(depsFile));
            foreach (var library in deps.RootElement.GetProperty("libraries").EnumerateObject())
            {
                var name = library.Name.Split('/')[0];
                var isProject = library.Value.GetProperty("type").GetString() == "project";
                if (IsTestOrTool(name) || (isProject && !productionNames.Contains(name)))
                {
                    offenders.Add($"{host}: depends on {library.Name}, a test or tool library or a project outside src/ and hosts/: tools and tests never ship with the app.");
                }
            }

            var runtimeFiles = deps.RootElement.GetProperty("targets").EnumerateObject()
                .SelectMany(target => target.Value.EnumerateObject())
                .Where(library => library.Value.TryGetProperty("runtime", out _))
                .SelectMany(library => library.Value.GetProperty("runtime").EnumerateObject().Select(file => (Library: library.Name, File: file.Name)));
            foreach (var (library, file) in runtimeFiles)
            {
                if (IsTestOrTool(Path.GetFileNameWithoutExtension(file)))
                {
                    offenders.Add($"{host}: {library} carries {file}: tools and tests never ship with the app.");
                }
            }
        }

        Assert.IsEmpty(offenders, string.Join(Environment.NewLine, offenders));
    }

    // The Aspire AppHost only orchestrates local runs; it is never deployed.
    private static bool ShipsAsAnApp(string project)
    {
        var document = XDocument.Load(project);
        var sdk = (string?)document.Root?.Attribute("Sdk") ?? string.Empty;
        var isExe = document.Descendants().Any(element => element.Name.LocalName == "OutputType" && element.Value.Trim().Equals("Exe", StringComparison.OrdinalIgnoreCase));
        var isAppHost = document.Descendants().Any(element =>
            element.Name.LocalName == "PackageReference" && (string?)element.Attribute("Include") == "Aspire.Hosting.AppHost");
        return !isAppHost && (isExe || sdk is "Microsoft.NET.Sdk.Web" or "Microsoft.NET.Sdk.Worker");
    }

    private static bool IsTestOrTool(string name) =>
        name.EndsWith(".TestAuth", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Decasoft.DevOpsPlatform.Tools.", StringComparison.OrdinalIgnoreCase)
        || TestPackageNameParts.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase))
        || TestPackagePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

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
