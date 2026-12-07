using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// Enforces the project references of docs/17: each layer may reference only the layers listed.
/// Reads the .csproj files, so a forbidden reference fails even before any code uses it.
/// </summary>
[TestClass]
public sealed class LayerReferenceTests
{
    private const string Prefix = "Decasoft.DevOpsPlatform.";
    private static readonly string[] ProductionFolders = ["src", "hosts"];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void DomainReferencesNoOtherProject() =>
        AssertReferences("src", "Domain");

    [TestMethod]
    public void ApplicationReferencesOnlyDomain() =>
        AssertReferences("src", "Application", "Domain");

    [TestMethod]
    public void PersistenceReferencesOnlyDomain() =>
        AssertReferences("src", "Infrastructure.Persistence", "Domain");

    [TestMethod]
    public void AzureAdaptersReferenceOnlyApplication() =>
        AssertReferences("src", "Infrastructure.Azure", "Application");

    [TestMethod]
    public void WebUiReferencesOnlyApplication() =>
        AssertReferences("src", "Web.UI", "Application");

    [TestMethod]
    public void ComponentTestsReferenceOnlyWebUiAndApplication()
    {
        AssertReferences("tests", "ComponentTests", "Application", "Web.UI");

        var root = RepositoryRoot();
        var project = Path.Combine(root, "tests", Prefix + "ComponentTests", Prefix + "ComponentTests.csproj");
        var projectFolder = Path.GetDirectoryName(project)! + Path.DirectorySeparatorChar;
        var elements = XDocument.Load(project).Descendants().ToArray();
        var assemblies = elements
            .Where(element => element.Name.LocalName == "Reference")
            .Select(element => ((string?)element.Attribute("Include") ?? string.Empty).Split(',')[0].Trim());
        foreach (var assembly in assemblies)
        {
            Assert.IsFalse(
                assembly.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase),
                $"ComponentTests references the assembly {assembly}: it gets the app's code only through its two project references.");
        }

        var files = elements
            .Where(element => element.Name.LocalName == "HintPath" && element.Parent?.Name.LocalName == "Reference")
            .Select(hint => hint.Value)
            .Concat(elements
                .Where(element => element.Name.LocalName == "Compile")
                .Select(element => (string?)element.Attribute("Include") ?? string.Empty))
            .Select(include => Path.GetFullPath(Path.Combine(projectFolder, include.Trim().Replace('\\', Path.DirectorySeparatorChar))));
        foreach (var file in files)
        {
            Assert.IsFalse(
                file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && !file.StartsWith(projectFolder, StringComparison.OrdinalIgnoreCase),
                $"ComponentTests takes {file} from another project's folder: it gets the app's code only through its two project references.");
        }
    }

    [TestMethod]
    public void NoProjectUsesLazyLoadingProxies()
    {
        foreach (var project in Directory.EnumerateFiles(RepositoryRoot(), "*.csproj", SearchOption.AllDirectories))
        {
            var packages = XDocument.Load(project).Descendants("PackageReference")
                .Select(element => (string?)element.Attribute("Include"));
            Assert.IsFalse(
                packages.Contains("Microsoft.EntityFrameworkCore.Proxies"),
                $"{Path.GetFileName(project)} references EF Core Proxies: lazy loading is not allowed (docs/17).");
        }
    }

    [TestMethod]
    public void NoProductionProjectReferencesATestAuthAssembly()
    {
        var productionProjects = ProductionFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), folder), "*.csproj", SearchOption.AllDirectories))
            .ToArray();
        Assert.IsNotEmpty(productionProjects);

        foreach (var project in productionProjects)
        {
            var references = XDocument.Load(project).Descendants()
                .Where(element => element.Name.LocalName is "ProjectReference" or "PackageReference" or "Reference")
                .Select(element => ((string?)element.Attribute("Include") ?? string.Empty).Split(',')[0].Replace('\\', '/').Trim())
                .Select(include => include.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? include[..^".csproj".Length] : include);
            Assert.IsFalse(
                references.Any(name => name.EndsWith(".TestAuth", StringComparison.OrdinalIgnoreCase)),
                $"{Path.GetFileName(project)} references a *.TestAuth assembly: the test sign-in handler stays in tests.");
        }
    }

    [TestMethod]
    public void NoProductionProjectReferencesAToolOrTestProject()
    {
        var root = RepositoryRoot();
        var productionRoots = ProductionFolders.Select(folder => Path.Combine(root, folder) + Path.DirectorySeparatorChar).ToArray();
        var productionProjects = ProductionFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.csproj", SearchOption.AllDirectories))
            .ToArray();
        Assert.IsNotEmpty(productionProjects);

        foreach (var project in productionProjects)
        {
            var referenced = XDocument.Load(project).Descendants("ProjectReference")
                .Select(element => ((string?)element.Attribute("Include") ?? string.Empty).Replace('\\', Path.DirectorySeparatorChar))
                .Select(include => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, include)));
            foreach (var reference in referenced)
            {
                Assert.IsTrue(
                    productionRoots.Any(productionRoot => reference.StartsWith(productionRoot, StringComparison.OrdinalIgnoreCase)),
                    $"{Path.GetFileName(project)} references {Path.GetFileName(reference)} outside src/ and hosts/: tools and tests never ship with the app.");
            }

            var elements = XDocument.Load(project).Descendants()
                .Where(element => element.Name.LocalName is "ProjectReference" or "PackageReference" or "Reference")
                .ToArray();
            var names = elements
                .Select(element => ((string?)element.Attribute("Include") ?? string.Empty).Split(',')[0].Replace('\\', '/').Trim())
                .Select(include => include[(include.LastIndexOf('/') + 1)..])
                .Select(name => Regex.Replace(name, @"\.(csproj|dll)$", string.Empty, RegexOptions.IgnoreCase));
            var hintPaths = elements
                .SelectMany(element => element.Elements().Where(child => child.Name.LocalName == "HintPath"))
                .Select(hint => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, hint.Value.Replace('\\', Path.DirectorySeparatorChar))));
            foreach (var name in names)
            {
                Assert.IsFalse(
                    name.StartsWith(Prefix + "Tools.", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Tests", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".TestAuth", StringComparison.OrdinalIgnoreCase),
                    $"{Path.GetFileName(project)} references {name}: tools and tests never ship with the app.");
            }

            foreach (var hintPath in hintPaths)
            {
                Assert.IsTrue(
                    productionRoots.Any(productionRoot => hintPath.StartsWith(productionRoot, StringComparison.OrdinalIgnoreCase)),
                    $"{Path.GetFileName(project)} references {hintPath} outside src/ and hosts/: tools and tests never ship with the app.");
            }
        }
    }

    [TestMethod]
    public async Task NoProductionProjectCompilesOrImportsCodeFromOutsideSrcAndHosts()
    {
        var root = RepositoryRoot();
        var productionProjects = ProductionFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.csproj", SearchOption.AllDirectories))
            .ToArray();
        Assert.IsNotEmpty(productionProjects);
        var offenders = new ConcurrentBag<string>();

        await Parallel.ForEachAsync(
            productionProjects,
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = TestContext.CancellationToken },
            async (project, cancellationToken) =>
            {
                foreach (var offender in await ProductionBuildFiles.CodeFromOutsideProductionAsync(root, project, restore: false, cancellationToken))
                {
                    offenders.Add(offender);
                }
            });

        Assert.IsEmpty(offenders, string.Join(Environment.NewLine, offenders.Order(StringComparer.Ordinal)));
    }

    [TestMethod]
    public void PersistenceDeclaresNoDtoOrViewModelTypes()
    {
        var folder = Path.Combine(RepositoryRoot(), "src", Prefix + "Infrastructure.Persistence");
        foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            Assert.DoesNotContain("Dto ", text, $"{Path.GetFileName(file)} mentions a DTO: repositories never know DTOs (docs/17).");
            Assert.DoesNotContain("ViewModel", text, $"{Path.GetFileName(file)} mentions a ViewModel (docs/17).");
        }
    }

    private static void AssertReferences(string folder, string project, params string[] allowed)
    {
        var path = Path.Combine(RepositoryRoot(), folder, Prefix + project, Prefix + project + ".csproj");
        var actual = XDocument.Load(path).Descendants("ProjectReference")
            // .csproj paths use '\' even on Linux; normalize before taking the file name.
            .Select(element => ((string?)element.Attribute("Include") ?? string.Empty).Replace('\\', '/'))
            .Select(include => Path.GetFileNameWithoutExtension(include))
            .Select(name => name.StartsWith(Prefix, StringComparison.Ordinal) ? name[Prefix.Length..] : name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        CollectionAssert.AreEqual(
            allowed.Order(StringComparer.Ordinal).ToArray(),
            actual,
            $"{project} may reference only [{string.Join(", ", allowed)}] but references [{string.Join(", ", actual)}].");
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
