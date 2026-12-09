using System.Collections.Concurrent;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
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
    private static readonly string[] AgentsHostPackages = ["Azure.Identity"];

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
    public void TheClaudeAdapterReferencesOnlyApplication() =>
        AssertReferences("src", "Infrastructure.Claude", "Application");

    // docs/23 §2: the process that reads untrusted model output holds nothing that reads Azure or SQL.
    [TestMethod]
    public void TheAgentsHostReferencesOnlyApplicationTheClaudeAdapterAndServiceDefaults() =>
        AssertReferences("hosts", "Hosts.Agents", "Application", "Infrastructure.Claude", "ServiceDefaults");

    [TestMethod]
    public void TheAgentsHostTakesNoDatabaseAzureEstateOrAzurePortPackageOrType()
    {
        var folder = Path.Combine(RepositoryRoot(), "hosts", Prefix + "Hosts.Agents");
        var packages = XDocument.Load(Path.Combine(folder, Prefix + "Hosts.Agents.csproj")).Descendants("PackageReference")
            .Select(element => (string?)element.Attribute("Include") ?? string.Empty)
            .ToArray();
        var sources = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"Application\.Azure|Infrastructure\.(Azure|Persistence)|EntityFrameworkCore|Azure\.ResourceManager|Microsoft\.Data\.SqlClient|Azure\.Security\.KeyVault"))
            .Select(Path.GetFileName)
            .ToArray();

        CollectionAssert.AreEqual(AgentsHostPackages, packages, "Azure.Identity only for its own Layer 1 token (docs/23 §2).");
        Assert.IsEmpty(sources, $"The Agents host names an Azure port, the database or an Azure estate client in: {string.Join(", ", sources)}.");
    }

    [TestMethod]
    public void NoProjectReferencesAClaudeAgentSdkAndOnlyTheClaudeAdapterMayTakeTheClaudeSdk()
    {
        var root = RepositoryRoot();
        var offenders = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
            .Where(project => !project.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(project => XDocument.Load(project).Descendants("PackageReference")
                .Select(element => (Project: Path.GetFileNameWithoutExtension(project), Package: (string?)element.Attribute("Include") ?? string.Empty)))
            .Where(reference =>
                Regex.IsMatch(reference.Package, @"claude.*agent|agent.*sdk", RegexOptions.IgnoreCase)
                || (reference.Package.Contains("Anthropic", StringComparison.OrdinalIgnoreCase) && reference.Project != Prefix + "Infrastructure.Claude"))
            .Select(reference => $"{reference.Project}: {reference.Package}")
            .ToArray();

        Assert.IsEmpty(offenders, string.Join(Environment.NewLine, offenders));
    }

    [TestMethod]
    public async Task ComponentTestsReferenceOnlyWebUiAndApplication()
    {
        AssertReferences("tests", "ComponentTests", "Application", "Web.UI");

        var root = RepositoryRoot();
        var project = Path.Combine(root, "tests", Prefix + "ComponentTests", Prefix + "ComponentTests.csproj");
        string[] reachable = [.. ((string[])["Application", "Web.UI", "Domain"]).Select(name => Path.Combine(root, "src", Prefix + name, Prefix + name + ".csproj"))];
        var offenders = new List<string>(await ProductionBuildFiles.CodeFromOutsideTestProjectAsync(root, project, reachable, TestContext.CancellationToken));
        offenders.AddRange(BuiltComponentTestsOffenders(root));

        Assert.IsEmpty(offenders, string.Join(Environment.NewLine, offenders));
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

    // The output of the last build in this test's configuration; a build older than the .csproj or any of its sources is read as it stands.
    private static IEnumerable<string> BuiltComponentTestsOffenders(string root)
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var folder = Path.Combine(root, "tests", Prefix + "ComponentTests", "bin", output.Parent!.Name, output.Name);
        var assembly = Path.Combine(folder, Prefix + "ComponentTests.dll");
        if (!File.Exists(assembly))
        {
            yield return $"{assembly} is missing: build the solution before this test.";
            yield break;
        }

        var applicationBringsDomain = ReadAssembly(Path.Combine(folder, Prefix + "Application.dll")).References.Contains(Prefix + "Domain");
        string[] allowed = [Prefix + "Application", Prefix + "Web.UI", .. applicationBringsDomain ? (string[])[Prefix + "Domain"] : []];
        var repositoryAssemblies = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (references, types) = ReadAssembly(assembly);
        foreach (var reference in references.Where(name =>
            (name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || repositoryAssemblies.Contains(name)) && !allowed.Contains(name)))
        {
            yield return $"ComponentTests.dll references {reference}: of the app's assemblies it may name only {string.Join(", ", allowed)}.";
        }

        foreach (var (space, name) in types.Where(type => type.Namespace != Prefix + "ComponentTests" && !type.Name.StartsWith('<')))
        {
            yield return $"ComponentTests.dll defines {space}.{name}: a type outside its own namespace came from a file of another project.";
        }
    }

    private static (string[] References, (string Namespace, string Name)[] Types) ReadAssembly(string path)
    {
        using var stream = File.OpenRead(path);
        using var image = new PEReader(stream);
        var reader = image.GetMetadataReader();
        return (
            [.. reader.AssemblyReferences.Select(handle => reader.GetString(reader.GetAssemblyReference(handle).Name))],
            [.. reader.TypeDefinitions.Select(reader.GetTypeDefinition)
                .Where(type => type.GetDeclaringType().IsNil)
                .Select(type => (reader.GetString(type.Namespace), reader.GetString(type.Name)))]);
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
