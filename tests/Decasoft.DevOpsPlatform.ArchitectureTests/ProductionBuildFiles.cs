using System.Xml.Linq;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

// Reads a production project's MSBuild files without MSBuild: the .csproj, every Directory.Build.props/.targets and
// Directory.Packages.props between it and the repository root, and what they import. Conditions count as true, and
// anything this cannot resolve is reported instead of skipped.
internal static class ProductionBuildFiles
{
    private const string Prefix = "Decasoft.DevOpsPlatform.";
    private static readonly string[] ProductionFolders = ["src", "hosts"];
    private static readonly string[] DirectoryFiles = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];
    private static readonly string[] PathItems = ["Compile", "Analyzer", "ProjectReference", "Reference"];
    private static readonly string[] PackageItems = ["PackageReference", "GlobalPackageReference"];

    public static IReadOnlyList<string> CodeFromOutsideProduction(string root, string project)
    {
        var projectDirectory = Path.GetDirectoryName(Path.GetFullPath(project))!;
        var productionRoots = ProductionFolders.Select(folder => Path.Combine(root, folder) + Path.DirectorySeparatorChar).ToArray();
        var offenders = new List<string>();
        var pending = new Queue<string>(DirectoryFilesAbove(root, projectDirectory).Prepend(Path.GetFullPath(project)));
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (pending.TryDequeue(out var file))
        {
            if (!visited.Add(file))
            {
                continue;
            }

            var fileDirectory = Path.GetDirectoryName(file)!;
            var shown = $"{Path.GetFileName(project)} ({Path.GetRelativePath(root, file)})";
            foreach (var element in XDocument.Load(file).Descendants())
            {
                var kind = element.Name.LocalName;
                if (kind == "Import")
                {
                    if (element.Attribute("Sdk") is not null)
                    {
                        continue;
                    }

                    var value = (string?)element.Attribute("Project") ?? string.Empty;
                    // An import path is relative to the file that imports it.
                    var imported = Resolve(value, fileDirectory, fileDirectory, projectDirectory);
                    if (imported is null || imported.IndexOfAny(['*', '?']) >= 0)
                    {
                        offenders.Add($"{shown} imports '{value}', which this test cannot follow.");
                    }
                    else if (File.Exists(imported))
                    {
                        pending.Enqueue(imported);
                    }

                    continue;
                }

                foreach (var include in ((string?)element.Attribute("Include") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (PackageItems.Contains(kind) || (kind == "Reference" && !LooksLikePath(include)))
                    {
                        if (IsToolOrTestName(include.Split(',')[0].Trim()))
                        {
                            offenders.Add($"{shown}: {kind} '{include}' is a tool or test assembly.");
                        }
                    }
                    else if (PathItems.Contains(kind))
                    {
                        // An item path is relative to the project being built, wherever the item is declared.
                        CheckPath(offenders, shown, kind, include, Resolve(include, projectDirectory, fileDirectory, projectDirectory), productionRoots);
                    }
                }

                if (kind == "HintPath")
                {
                    CheckPath(offenders, shown, kind, element.Value, Resolve(element.Value.Trim(), projectDirectory, fileDirectory, projectDirectory), productionRoots);
                }
            }
        }

        return offenders;
    }

    private static IEnumerable<string> DirectoryFilesAbove(string root, string projectDirectory)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        for (var directory = new DirectoryInfo(projectDirectory); directory is not null; directory = directory.Parent)
        {
            foreach (var name in DirectoryFiles)
            {
                var candidate = Path.Combine(directory.FullName, name);
                if (File.Exists(candidate))
                {
                    yield return candidate;
                }
            }

            if (string.Equals(directory.FullName.TrimEnd(Path.DirectorySeparatorChar), fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }
        }
    }

    private static void CheckPath(List<string> offenders, string shown, string kind, string include, string? path, string[] productionRoots)
    {
        if (path is null)
        {
            offenders.Add($"{shown}: {kind} '{include}' cannot be resolved by this test.");
        }
        else if (!productionRoots.Any(productionRoot => path.StartsWith(productionRoot, StringComparison.OrdinalIgnoreCase)))
        {
            offenders.Add($"{shown}: {kind} '{include}' is outside src/ and hosts/: tools and tests never ship with the app.");
        }
    }

    private static string? Resolve(string value, string baseDirectory, string fileDirectory, string projectDirectory)
    {
        var separator = Path.DirectorySeparatorChar;
        var text = value
            .Replace("$(MSBuildThisFileDirectory)", fileDirectory + separator, StringComparison.OrdinalIgnoreCase)
            .Replace("$(MSBuildProjectDirectory)", projectDirectory, StringComparison.OrdinalIgnoreCase)
            .Replace('\\', separator)
            .Replace('/', separator);
        if (text.Contains("$(", StringComparison.Ordinal) || text.Contains("@(", StringComparison.Ordinal) || text.Contains("%(", StringComparison.Ordinal))
        {
            return null;
        }

        // A wildcard can match any depth, so a '..' after it could climb out of any folder.
        var wildcard = text.IndexOfAny(['*', '?']);
        if (wildcard >= 0 && text[wildcard..].Split(separator).Contains(".."))
        {
            return null;
        }

        return Path.GetFullPath(Path.Combine(baseDirectory, text));
    }

    private static bool LooksLikePath(string include) =>
        include.Contains('/', StringComparison.Ordinal)
        || include.Contains('\\', StringComparison.Ordinal)
        || include.Contains("$(", StringComparison.Ordinal)
        || include.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
        || include.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    private static bool IsToolOrTestName(string name) =>
        name.StartsWith(Prefix + "Tools.", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Tests", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".TestAuth", StringComparison.OrdinalIgnoreCase);
}
