namespace Decasoft.DevOpsPlatform.ArchitectureTests;

[TestClass]
public sealed class ProductionBuildFilesTests
{
    private const string Project = "src/App/App.csproj";

    [TestMethod]
    [DataRow(Project, """<Compile Include="..\..\tools\LocalOidc\Leak.cs" Link="Leak.cs" />""")]
    [DataRow(Project, """<Compile Include="..\..\tests\**\*.cs" />""")]
    [DataRow(Project, """<Compile Include="$(MSBuildProjectDirectory)\..\..\tests\Leak.cs" />""")]
    [DataRow("Directory.Build.props", """<Compile Include="$(MSBuildThisFileDirectory)tests\Leak.cs" />""")]
    [DataRow("Directory.Build.targets", """<Target Name="Leak" BeforeTargets="CoreCompile"><ItemGroup><Compile Include="..\..\tools\Leak.cs" /></ItemGroup></Target>""")]
    [DataRow("src/Directory.Build.props", """<ProjectReference Include="..\..\tests\Some.Tests\Some.Tests.csproj" />""")]
    [DataRow("Directory.Build.props", """<Analyzer Include="..\..\tools\Generator\Generator.dll" />""")]
    [DataRow("Directory.Build.props", """<Reference Include="Leak"><HintPath>..\..\tests\Leak.dll</HintPath></Reference>""")]
    [DataRow("Directory.Packages.props", """<GlobalPackageReference Include="Decasoft.DevOpsPlatform.TestAuth" />""")]
    [DataRow("Directory.Build.props", """<PackageReference Include="Decasoft.DevOpsPlatform.Tools.LocalOidc" />""")]
    [DataRow("Directory.Build.props", """<Compile Include="$(LeakRoot)Leak.cs" />""")]
    [DataRow(Project, """<Compile Include="**\..\..\..\tests\Leak.cs" />""")]
    public void ABuildFileItemThatBringsInCodeFromOutsideSrcAndHostsIsReported(string file, string item)
    {
        using var repository = new FakeRepository();
        repository.Write(file, item);

        var offenders = ProductionBuildFiles.CodeFromOutsideProduction(repository.Root, repository.PathOf(Project));

        Assert.HasCount(1, offenders);
        Assert.Contains(Path.GetFileName(file), offenders[0]);
    }

    [TestMethod]
    [DataRow("""<Import Project="build\Leak.props" />""")]
    [DataRow("""<Import Project="$(MSBuildThisFileDirectory)build\Leak.props" Condition="'$(Configuration)' == 'Release'" />""")]
    public void AnItemInAnImportedFileIsReported(string import)
    {
        using var repository = new FakeRepository();
        repository.Write("Directory.Build.props", import);
        repository.Write("build/Leak.props", """<Compile Include="..\..\tests\Leak.cs" />""");

        var offenders = ProductionBuildFiles.CodeFromOutsideProduction(repository.Root, repository.PathOf(Project));

        Assert.HasCount(1, offenders);
        Assert.Contains("Leak.props", offenders[0]);
    }

    [TestMethod]
    [DataRow("""<Import Project="$(LeakProps)" />""")]
    [DataRow("""<Import Project="build\*.props" />""")]
    public void AnImportThisTestCannotFollowIsReported(string import)
    {
        using var repository = new FakeRepository();
        repository.Write("Directory.Build.targets", import);

        var offenders = ProductionBuildFiles.CodeFromOutsideProduction(repository.Root, repository.PathOf(Project));

        Assert.HasCount(1, offenders);
        Assert.Contains("cannot follow", offenders[0]);
    }

    [TestMethod]
    public void ItemsInsideSrcAndHostsAndOrdinaryPackagesAreNotReported()
    {
        using var repository = new FakeRepository();
        repository.Write(Project, """
            <Compile Include="Generated\*.cs" />
            <Compile Include="$(MSBuildThisFileDirectory)..\Shared\Shared.cs" />
            <ProjectReference Include="..\..\hosts\Defaults\Defaults.csproj" />
            <PackageReference Include="Microsoft.Identity.Web" />
            <Reference Include="System.Xml" />
            """);
        repository.Write("Directory.Build.props", """<Import Project="$(MSBuildThisFileDirectory)build\Shared.props" /><Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />""");
        repository.Write("build/Shared.props", """<Compile Include="$(MSBuildProjectDirectory)\Extra.cs" />""");
        repository.Write("tests/Directory.Build.props", """<Compile Include="..\tools\Leak.cs" />""");

        var offenders = ProductionBuildFiles.CodeFromOutsideProduction(repository.Root, repository.PathOf(Project));

        Assert.IsEmpty(offenders, string.Join(Environment.NewLine, offenders));
    }

    private sealed class FakeRepository : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("devopsapp-build-files-");

        public FakeRepository() => Write(Project, string.Empty);

        public string Root => _root.FullName;

        public string PathOf(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

        public void Write(string relative, string items)
        {
            items = items.Trim();
            var path = PathOf(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var sdk = relative.EndsWith(".csproj", StringComparison.Ordinal) ? " Sdk=\"Microsoft.NET.Sdk\"" : string.Empty;
            var body = items.StartsWith("<Import", StringComparison.Ordinal) || items.StartsWith("<Target", StringComparison.Ordinal)
                ? items
                : $"<ItemGroup>{items}</ItemGroup>";
            File.WriteAllText(path, $"<Project{sdk}>{body}</Project>");
        }

        public void Dispose() => _root.Delete(recursive: true);
    }
}
