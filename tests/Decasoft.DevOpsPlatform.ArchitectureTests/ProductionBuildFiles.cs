using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

// Asks MSBuild what a production project or the component test project really compiles in Release and which files it imports;
// a short static check covers what that run cannot see: targets that run tasks, and conditions on properties that differ in the real build.
internal static partial class ProductionBuildFiles
{
    // CI builds on Linux, where SRC/ is not src/.
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly string[] ProductionFolders = ["src", "hosts"];
    private static readonly string[] RootBuildFiles = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];
    private static readonly string[] SourceOptions = ["additionalfile", "embed"];
    private static readonly string[] AssemblyOptions = ["reference", "analyzer", "link", "addmodule"];
    private static readonly string[] EvaluationProperties = ["SkipCompilerExecution", "ProvideCommandLineArgs", "BuildProjectReferences", "NonExistentFile"];
    private static readonly TimeSpan MSBuildTimeout = TimeSpan.FromMinutes(3);

    public static Task<IReadOnlyList<string>> CodeFromOutsideProductionAsync(string root, string project, bool restore, CancellationToken cancellationToken) =>
        CodeFromOutsideAsync(root, project, places => new Rules(
            Code: places.Production,
            ImportFiles: [],
            Projects: places.Production,
            Assemblies: [.. places.Production, places.DotnetRoot, places.NuGetRoot],
            Analyzers: [.. places.Production, places.DotnetRoot, places.NuGetRoot],
            Where: "outside src/ and hosts/",
            Why: "tools and tests never ship with the app"), restore, cancellationToken);

    // Unlike a production project, its analyzers may come only from NuGet or the .NET SDK.
    public static Task<IReadOnlyList<string>> CodeFromOutsideTestProjectAsync(string root, string project, IReadOnlyList<string> referencedProjects, CancellationToken cancellationToken) =>
        CodeFromOutsideAsync(root, project, places =>
        {
            var own = Path.GetDirectoryName(Path.GetFullPath(project))! + Path.DirectorySeparatorChar;
            string[] projects = [.. referencedProjects.Select(referenced => Path.GetDirectoryName(Path.GetFullPath(referenced))! + Path.DirectorySeparatorChar)];
            return new Rules(
                Code: [own],
                ImportFiles: [Path.Combine(places.Root, "tests", "Directory.Build.props")],
                Projects: projects,
                Assemblies: [own, .. projects, places.DotnetRoot, places.NuGetRoot],
                Analyzers: [places.DotnetRoot, places.NuGetRoot],
                Where: "outside the project's folder and the projects it may reference",
                Why: "it gets the app's code only through those references");
        }, restore: false, cancellationToken);

    private static async Task<IReadOnlyList<string>> CodeFromOutsideAsync(string root, string project, Func<Places, Rules> rulesFor, bool restore, CancellationToken cancellationToken)
    {
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        project = Path.GetFullPath(project);
        var shown = Path.GetFileName(project);
        var places = new Places(root);
        var rules = rulesFor(places);
        var offenders = new List<string>();

        for (var directory = Path.GetDirectoryName(project); directory is not null && IsUnder(directory + Path.DirectorySeparatorChar, [root]); directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, "Directory.Build.rsp")))
            {
                offenders.Add($"{shown}: {Path.GetRelativePath(root, Path.Combine(directory, "Directory.Build.rsp"))} passes MSBuild switches to every build.");
            }
        }

        var preprocessed = Path.Combine(Path.GetTempPath(), $"devopsapp-pp-{Guid.NewGuid():N}.xml");
        try
        {
            var (preprocessExit, preprocessOutput, preprocessError) = await RunMSBuildAsync(root, [project, "-p:Configuration=Release", $"-pp:{preprocessed}"], cancellationToken);
            if (preprocessExit != 0 || !File.Exists(preprocessed))
            {
                offenders.Add($"{shown}: MSBuild could not evaluate it: {Tail(preprocessOutput + preprocessError)}");
                return offenders;
            }

            CheckImports(offenders, shown, root, project, places, rules, XDocument.Load(preprocessed));
        }
        finally
        {
            File.Delete(preprocessed);
        }

        // NonExistentFile is an input of CoreCompile: naming a missing file makes it run even when the build is up to date.
        string[] arguments =
        [
            project, "-p:Configuration=Release", "-t:CoreCompile", "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true",
            "-p:BuildProjectReferences=false", "-p:NonExistentFile=__NonExistentSubDir__/__NonExistentFile__",
            "-getItem:CscCommandLineArgs,Compile,ProjectReference,Reference,ReferencePath,Analyzer",
        ];
        var (exit, output, error) = await RunMSBuildAsync(root, restore ? [.. arguments, "-restore"] : arguments, cancellationToken);
        var items = exit == 0 ? ReadItems(output) : [];
        if (!items.TryGetValue("CscCommandLineArgs", out var compilerArguments) || compilerArguments.Count == 0)
        {
            offenders.Add($"{shown}: MSBuild gave no compiler arguments: {Tail(output + error)}");
            return offenders;
        }

        // Items count even when they never reach the compiler (an unresolved reference, a project not built yet).
        var projectDirectory = Path.GetDirectoryName(project)!;
        var itemRules = new (string Type, string[] Allowed)[]
        {
            ("Compile", rules.Code),
            ("ProjectReference", rules.Projects),
            ("Reference", rules.Assemblies),
            ("ReferencePath", rules.Assemblies),
            ("Analyzer", rules.Analyzers),
        };
        foreach (var (type, allowed) in itemRules)
        {
            foreach (var item in items.GetValueOrDefault(type, []))
            {
                RequireUnder(offenders, shown, type, item.GetValueOrDefault("FullPath", item["Identity"]), allowed, rules);
                if (item.TryGetValue("HintPath", out var hintPath) && hintPath.Length > 0)
                {
                    RequireUnder(offenders, shown, "HintPath", Resolve(projectDirectory, hintPath), allowed, rules);
                }
            }
        }

        foreach (var argument in compilerArguments.Select(item => item["Identity"]))
        {
            var (option, value) = Split(argument);
            if (option is null || SourceOptions.Contains(option))
            {
                RequireUnder(offenders, shown, option ?? "source", Resolve(projectDirectory, value), rules.Code, rules);
            }
            else if (AssemblyOptions.Contains(option))
            {
                RequireUnder(offenders, shown, option, Resolve(projectDirectory, value), option == "analyzer" ? rules.Analyzers : rules.Assemblies, rules);
            }
        }

        return offenders;
    }

    private static void CheckImports(List<string> offenders, string shown, string root, string project, Places places, Rules rules, XDocument preprocessed)
    {
        var repositoryFiles = new HashSet<string>(StringComparer.FromComparison(PathComparison)) { project };
        var definedProperties = preprocessed.Descendants()
            .Where(element => element.Parent?.Name.LocalName.Equals("PropertyGroup", StringComparison.OrdinalIgnoreCase) == true)
            .Select(element => element.Name.LocalName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var comment in preprocessed.DescendantNodes().OfType<XComment>())
        {
            var fromSdk = comment.Value.Contains("Sdk=\"", StringComparison.Ordinal);
            var files = comment.Value.Split('\n')
                .Select(line => line.Trim())
                .Where(line => Path.IsPathRooted(line) && File.Exists(line))
                .Select(Path.GetFullPath);
            foreach (var file in files)
            {
                if (fromSdk && !IsUnder(file, [places.DotnetRoot]))
                {
                    offenders.Add($"{shown}: an MSBuild SDK resolves to {file}, outside the installed .NET SDK.");
                }
                else if (IsUnder(file, [root]))
                {
                    if (!IsUnder(file, rules.Code)
                        && !RootBuildFiles.Any(name => string.Equals(file, root + name, PathComparison))
                        && !rules.ImportFiles.Any(allowed => string.Equals(file, allowed, PathComparison)))
                    {
                        offenders.Add($"{shown}: imports {Path.GetRelativePath(root, file)}, {rules.Where}.");
                    }

                    repositoryFiles.Add(file);
                }
                else if (!IsUnder(file, [places.DotnetRoot, places.NuGetRoot]))
                {
                    offenders.Add($"{shown}: imports {file}, outside the repository, the .NET SDK and the NuGet packages folder.");
                }
            }
        }

        foreach (var file in repositoryFiles)
        {
            var text = File.ReadAllText(file);
            var shownFile = Path.GetRelativePath(root, file);
            if (XDocument.Parse(text).Descendants().Any(element =>
                element.Name.LocalName.Equals("Target", StringComparison.OrdinalIgnoreCase)
                || element.Name.LocalName.Equals("UsingTask", StringComparison.OrdinalIgnoreCase)))
            {
                offenders.Add($"{shown}: {shownFile} declares a Target or UsingTask, which can copy or generate code this test cannot see.");
            }

            foreach (var property in EvaluationProperties.Where(property => text.Contains(property, StringComparison.OrdinalIgnoreCase)))
            {
                offenders.Add($"{shown}: {shownFile} uses {property}, which this test sets to read the compiler's arguments.");
            }

            CheckBuildContextProperties(offenders, shown, shownFile, text, definedProperties, IsRestoreOutput(file, project));
        }
    }

    // NuGet writes these on every restore, in CI too; they read UserProfile and ExcludeRestorePackageImports undefined.
    private static bool IsRestoreOutput(string file, string project) =>
        ((string[])[".nuget.g.props", ".nuget.g.targets"]).Any(suffix =>
            string.Equals(file, Path.Combine(Path.GetDirectoryName(project)!, "obj", Path.GetFileName(project) + suffix), PathComparison));

    // This check evaluates the project alone; CI builds through the solution, publish adds its own properties, and any
    // property no build file defines comes from the environment, so a condition on any of them can hide an item from it.
    private static void CheckBuildContextProperties(List<string> offenders, string shown, string shownFile, string text, HashSet<string> definedProperties, bool restoreOutput)
    {
        if (EnvironmentFunction().IsMatch(text))
        {
            offenders.Add($"{shown}: {shownFile} reads System.Environment, which differs between this check and the build that ships.");
        }

        var names = PropertyReference().Matches(text).Select(match => match.Groups["name"].Value).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (BuildContextProperty().IsMatch(name))
            {
                offenders.Add($"{shown}: {shownFile} reads {name}, which a solution build or a publish sets and this check does not.");
            }
            else if (!restoreOutput && !definedProperties.Contains(name) && !name.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase))
            {
                offenders.Add($"{shown}: {shownFile} reads {name}, which no build file defines, so only the environment or the command line sets it.");
            }
        }
    }

    [GeneratedRegex(@"\$\(\s*(?<name>[A-Za-z_][A-Za-z0-9_\-]*)\s*[\).]")]
    private static partial Regex PropertyReference();

    [GeneratedRegex(@"^(BuildingSolutionFile|CurrentSolutionConfigurationContents|Solution\w*|_IsPublishing|DeployOnBuild)$", RegexOptions.IgnoreCase)]
    private static partial Regex BuildContextProperty();

    [GeneratedRegex(@"\[\s*System\.Environment\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex EnvironmentFunction();

    private static Dictionary<string, List<Dictionary<string, string>>> ReadItems(string output)
    {
        var start = output.IndexOf('{', StringComparison.Ordinal);
        if (start < 0)
        {
            return [];
        }

        // MSBuild may print warnings after the JSON, so only the first value is read.
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(output[start..]));
        using var json = JsonDocument.ParseValue(ref reader);
        if (!json.RootElement.TryGetProperty("Items", out var items))
        {
            return [];
        }

        return items.EnumerateObject().ToDictionary(
            type => type.Name,
            type => type.Value.EnumerateArray()
                .Select(item => item.EnumerateObject().ToDictionary(metadata => metadata.Name, metadata => metadata.Value.GetString() ?? string.Empty))
                .ToList());
    }

    // A rooted Unix source path also starts with '/', but has another '/' before any ':'.
    private static (string? Option, string Value) Split(string argument)
    {
        if (argument.StartsWith('/'))
        {
            var colon = argument.IndexOf(':', StringComparison.Ordinal);
            var name = colon < 0 ? argument[1..] : argument[1..colon];
            if (!name.Contains('/', StringComparison.Ordinal))
            {
                return (name.ToLowerInvariant(), colon < 0 ? string.Empty : argument[(colon + 1)..]);
            }
        }

        return (null, argument);
    }

    private static string Resolve(string projectDirectory, string value) =>
        Path.GetFullPath(Path.Combine(projectDirectory, value.Trim('"').Replace('\\', Path.DirectorySeparatorChar)));

    private static void RequireUnder(List<string> offenders, string shown, string kind, string path, IReadOnlyCollection<string> allowed, Rules rules)
    {
        if (!IsUnder(path, allowed))
        {
            offenders.Add($"{shown}: {kind} {path} is {rules.Where}: {rules.Why}.");
        }
    }

    private static bool IsUnder(string path, IEnumerable<string> folders) =>
        folders.Any(folder => path.StartsWith(folder, PathComparison));

    private static async Task<(int ExitCode, string Output, string Error)> RunMSBuildAsync(string root, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            // From the repository root, so its global.json picks the SDK.
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in (string[])["msbuild", "-nologo", "-nodeReuse:false", .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        // Variables the test run inherits from its own MSBuild would steer the child away from what a plain build sees.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(name);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("dotnet msbuild did not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(MSBuildTimeout);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }

    private static string Tail(string output) => output.Length <= 2000 ? output : output[^2000..];

    private sealed record Rules(string[] Code, string[] ImportFiles, string[] Projects, string[] Assemblies, string[] Analyzers, string Where, string Why);

    private sealed class Places
    {
        public Places(string root)
        {
            Root = root;
            Production = [.. ProductionFolders.Select(folder => root + folder + Path.DirectorySeparatorChar)];
            // From the test process, not from MSBuild properties a build file could redefine.
            DotnetRoot = Folder(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
            NuGetRoot = Folder(Environment.GetEnvironmentVariable("NUGET_PACKAGES")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages"));
            if (IsUnder(DotnetRoot, [root]) || IsUnder(NuGetRoot, [root]))
            {
                throw new InvalidOperationException("The .NET SDK or the NuGet packages folder is inside the repository, so this test cannot tell them apart.");
            }
        }

        public string Root { get; }

        public string[] Production { get; }

        public string DotnetRoot { get; }

        public string NuGetRoot { get; }

        private static string Folder(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }
}
