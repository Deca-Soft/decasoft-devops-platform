namespace Decasoft.DevOpsPlatform.ArchitectureTests;

// Each case builds a one-project repository in a temporary folder and runs the real check on it with MSBuild.
[TestClass]
public sealed class ProductionBuildFilesTests
{
    private const string Project = "src/App/App.csproj";
    private const string LeakProps = """<Project><ItemGroup><Compile Include="$(MSBuildThisFileDirectory)Leak.cs" /></ItemGroup></Project>""";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("compile in lower case", Project, """<ItemGroup><compile Include="..\..\tests\Leak.cs" /></ItemGroup>""", "source")]
    [DataRow("COMPILE in Directory.Build.targets", "Directory.Build.targets", """<ItemGroup><COMPILE Include="$(MSBuildThisFileDirectory)tests\Leak.cs" /></ItemGroup>""", "source")]
    [DataRow("projectreference in lower case", Project, """<ItemGroup><projectreference Include="..\..\tests\Leak\Leak.csproj" /></ItemGroup>""", "ProjectReference")]
    [DataRow("HintPath as an attribute", Project, """<ItemGroup><Reference Include="Decasoft.DevOpsPlatform.ArchitectureTests" HintPath="..\..\tests\lib\Decasoft.DevOpsPlatform.ArchitectureTests.dll" /></ItemGroup>""", "HintPath")]
    [DataRow("CustomBeforeMicrosoftCommonProps", "Directory.Build.props", """<PropertyGroup><CustomBeforeMicrosoftCommonProps>$(MSBuildThisFileDirectory)tests\Leak.props</CustomBeforeMicrosoftCommonProps></PropertyGroup>""", "Leak.props")]
    [DataRow("CustomAfterMicrosoftCSharpTargets", "Directory.Build.props", """<PropertyGroup><CustomAfterMicrosoftCSharpTargets>$(MSBuildThisFileDirectory)tests\Leak.props</CustomAfterMicrosoftCSharpTargets></PropertyGroup>""", "Leak.props")]
    [DataRow("DirectoryBuildTargetsPath", "Directory.Build.props", """<PropertyGroup><DirectoryBuildTargetsPath>$(MSBuildThisFileDirectory)tests\Leak.props</DirectoryBuildTargetsPath></PropertyGroup>""", "Leak.props")]
    [DataRow("the project's .user file", "src/App/App.csproj.user", """<ItemGroup><Compile Include="..\..\tests\Leak.cs" /></ItemGroup>""", "source")]
    [DataRow("a target that copies into obj", Project, """<Target Name="Leak" BeforeTargets="CoreCompile"><Copy SourceFiles="..\..\tests\Leak.cs" DestinationFolder="$(IntermediateOutputPath)" /><ItemGroup><Compile Include="$(IntermediateOutputPath)Leak.cs" /></ItemGroup></Target>""", "Target")]
    [DataRow("a ReferencePath added in a target", "Directory.Build.targets", """<Target Name="Leak" AfterTargets="ResolveAssemblyReferences"><ItemGroup><ReferencePath Include="$(MSBuildThisFileDirectory)tests\lib\Decasoft.DevOpsPlatform.ArchitectureTests.dll" /></ItemGroup></Target>""", "Target")]
    [DataRow("an Analyzer item", "Directory.Build.props", """<ItemGroup><Analyzer Include="$(MSBuildThisFileDirectory)tests\lib\Decasoft.DevOpsPlatform.ArchitectureTests.dll" /></ItemGroup>""", "analyzer")]
    [DataRow("an Sdk element", Project, """<Sdk Name="Leak.Sdk" />""", "could not evaluate")]
    [DataRow("a missing import", "Directory.Build.props", """<Import Project="missing.props" />""", "could not evaluate")]
    [DataRow("Directory.Build.rsp", "Directory.Build.rsp", "-p:Leak=true", "Directory.Build.rsp")]
    [DataRow("a condition on the check's own run", Project, """<ItemGroup><Compile Include="..\..\tests\Leak.cs" Condition="'$(SkipCompilerExecution)' != 'true'" /></ItemGroup>""", "SkipCompilerExecution")]
    [DataRow("a Release-only item", Project, """<ItemGroup Condition="'$(Configuration)' == 'Release'"><Compile Include="..\..\tests\Leak.cs" /></ItemGroup>""", "source")]
    public async Task BuildInputThatBringsCodeFromOutsideSrcAndHostsIsReported(string route, string file, string content, string expected)
    {
        using var repository = new FakeRepository();
        repository.Add(file, content);

        var offenders = await ProductionBuildFiles.CodeFromOutsideProductionAsync(repository.Root, repository.PathOf(Project), restore: true, TestContext.CancellationToken);

        Assert.IsTrue(offenders.Any(offender => offender.Contains(expected, StringComparison.Ordinal)), $"{route}: {string.Join(Environment.NewLine, offenders)}");
    }

    [TestMethod]
    public async Task AProjectThatCompilesOnlyItsOwnFilesIsNotReported()
    {
        using var repository = new FakeRepository();
        repository.Add("Directory.Build.props", """<PropertyGroup><Nullable>enable</Nullable></PropertyGroup>""");
        repository.Add(Project, """<ItemGroup><Compile Include="$(MSBuildThisFileDirectory)..\Shared\Shared.cs" /></ItemGroup>""");

        var offenders = await ProductionBuildFiles.CodeFromOutsideProductionAsync(repository.Root, repository.PathOf(Project), restore: true, TestContext.CancellationToken);

        Assert.IsEmpty(offenders, string.Join(Environment.NewLine, offenders));
    }

    private sealed class FakeRepository : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("devopsapp-build-files-");

        public FakeRepository()
        {
            File.Copy(Path.Combine(UiSources.RepositoryRoot(), "global.json"), PathOf("global.json"));
            Write(Project, LibraryProject(string.Empty));
            Write("src/App/App.cs", "namespace App;\n\npublic static class App\n{\n}\n");
            Write("src/Shared/Shared.cs", "namespace App;\n\npublic static class Shared\n{\n}\n");
            Write("tests/Leak.cs", "namespace App;\n\npublic static class Leak\n{\n}\n");
            Write("tests/Leak.props", LeakProps);
            Write("tests/Leak/Leak.csproj", LibraryProject(string.Empty));
            Directory.CreateDirectory(PathOf("tests/lib"));
            File.Copy(typeof(ProductionBuildFilesTests).Assembly.Location, PathOf("tests/lib/Decasoft.DevOpsPlatform.ArchitectureTests.dll"));
        }

        public string Root => _root.FullName;

        public string PathOf(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

        public void Add(string relative, string content)
        {
            if (relative.EndsWith(".rsp", StringComparison.Ordinal))
            {
                Write(relative, content);
            }
            else if (relative == Project)
            {
                Write(relative, LibraryProject(content));
            }
            else
            {
                Write(relative, $"<Project>{content}</Project>");
            }
        }

        public void Dispose() => _root.Delete(recursive: true);

        private static string LibraryProject(string content) =>
            $"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>{content}</Project>""";

        private void Write(string relative, string content)
        {
            var path = PathOf(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
    }
}
