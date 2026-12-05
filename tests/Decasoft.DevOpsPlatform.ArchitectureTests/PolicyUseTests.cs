using System.Text.RegularExpressions;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>The SignedIn policy lets roleless accounts through; outside the layout's sign-out form it would undo deny by default.</summary>
[TestClass]
public sealed partial class PolicyUseTests
{
    private static readonly string[] ProductionFolders = ["src", "hosts"];

    private static readonly string[] AllowedFiles =
    [
        "hosts/Decasoft.DevOpsPlatform.Hosts.Web/Components/Layout/MainLayout.razor",
        "hosts/Decasoft.DevOpsPlatform.Hosts.Web/Program.cs",
        "src/Decasoft.DevOpsPlatform.Web.UI/AuthorizationPolicies.cs",
    ];

    [TestMethod]
    public void OnlyTheLayoutUsesTheSignedInPolicy()
    {
        var root = UiSources.RepositoryRoot();
        var sources = ProductionFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.*", SearchOption.AllDirectories))
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(file => (RelativePath: Path.GetRelativePath(root, file), Source: File.ReadAllText(file)))
            .ToList();

        var offenders = FilesUsingThePolicy(sources);

        Assert.IsTrue(sources.Any(source => source.RelativePath.Replace('\\', '/') == AllowedFiles[0] && UsesThePolicy(source.Source)),
            "The layout no longer uses the SignedIn policy: the check no longer matches the sources.");
        Assert.IsEmpty(offenders, $"Only the layout's sign-out form may use the SignedIn policy; found in: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    public void TheCheckFindsThePolicyByNameValueStaticImportOrAliasOutsideTheAllowedPaths()
    {
        (string, string)[] sources =
        [
            ("src/Decasoft.DevOpsPlatform.Web.UI/Pages/MainLayout.razor", """<AuthorizeView Policy="@AuthorizationPolicies.SignedIn">"""),
            ("src/Decasoft.DevOpsPlatform.Web.UI/Pages/Literal.razor", """<AuthorizeView Policy="SignedIn">"""),
            ("src/Decasoft.DevOpsPlatform.Web.UI/Pages/Unquoted.razor", "<AuthorizeView Policy=SignedIn>"),
            ("src/Decasoft.DevOpsPlatform.Web.UI/Pages/Attribute.razor", """@attribute [Authorize(Policy = "signedin")]"""),
            ("src/Decasoft.DevOpsPlatform.Web.UI/Pages/NameOf.cs", "[Authorize(Policy = nameof(AuthorizationPolicies.SignedIn))]"),
            ("src/Decasoft.DevOpsPlatform.Web.UI/_Imports.razor", "@using static Decasoft.DevOpsPlatform.Web.UI.AuthorizationPolicies"),
            ("hosts/Decasoft.DevOpsPlatform.Hosts.Web/GlobalUsings.cs", "global using static Decasoft.DevOpsPlatform.Web.UI.AuthorizationPolicies;"),
            ("src/Decasoft.DevOpsPlatform.Web.UI/Pages/Alias.cs", "using Policies = Decasoft.DevOpsPlatform.Web.UI.AuthorizationPolicies;"),
            ("src/Decasoft.DevOpsPlatform.Web.UI/Pages/Alias.razor", "@using Policies = Decasoft.DevOpsPlatform.Web.UI.AuthorizationPolicies"),
            ("src/Decasoft.DevOpsPlatform.Web.UI/Pages/SingleQuoted.razor", "<AuthorizeView Policy='SignedIn'>"),
            ("src/Decasoft.DevOpsPlatform.Web.UI/Pages/Spaced.cs", "[Authorize(Policy = AuthorizationPolicies . SignedIn)]"),
            ("src/Decasoft.DevOpsPlatform.Web.UI/Pages/SpacedAlias.cs", "using P = Decasoft.DevOpsPlatform.Web.UI . AuthorizationPolicies;"),
            ("src/Decasoft.DevOpsPlatform.Web.UI/Pages/SpacedStatic.cs", "using static global :: Decasoft . DevOpsPlatform.Web.UI . AuthorizationPolicies;"),
            ("hosts/Decasoft.DevOpsPlatform.Hosts.Web/Program.cs", "global using P = Decasoft.DevOpsPlatform.Web.UI.AuthorizationPolicies;"),
            ("src/Decasoft.DevOpsPlatform.Web.UI/AuthorizationPolicies.cs", "global using static Decasoft.DevOpsPlatform.Web.UI.AuthorizationPolicies;"),
            ("hosts/Decasoft.DevOpsPlatform.Hosts.Web/Components/Layout/MainLayout.razor", """<AuthorizeView Policy="@AuthorizationPolicies.SignedIn">"""),
            ("hosts/Decasoft.DevOpsPlatform.Hosts.Web/SignedInUser.cs", "internal sealed class SignedInUser : ICurrentUser"),
        ];

        string[] expected =
        [
            "src/Decasoft.DevOpsPlatform.Web.UI/Pages/MainLayout.razor",
            "src/Decasoft.DevOpsPlatform.Web.UI/Pages/Literal.razor",
            "src/Decasoft.DevOpsPlatform.Web.UI/Pages/Unquoted.razor",
            "src/Decasoft.DevOpsPlatform.Web.UI/Pages/Attribute.razor",
            "src/Decasoft.DevOpsPlatform.Web.UI/Pages/NameOf.cs",
            "src/Decasoft.DevOpsPlatform.Web.UI/_Imports.razor",
            "hosts/Decasoft.DevOpsPlatform.Hosts.Web/GlobalUsings.cs",
            "src/Decasoft.DevOpsPlatform.Web.UI/Pages/Alias.cs",
            "src/Decasoft.DevOpsPlatform.Web.UI/Pages/Alias.razor",
            "src/Decasoft.DevOpsPlatform.Web.UI/Pages/SingleQuoted.razor",
            "src/Decasoft.DevOpsPlatform.Web.UI/Pages/Spaced.cs",
            "src/Decasoft.DevOpsPlatform.Web.UI/Pages/SpacedAlias.cs",
            "src/Decasoft.DevOpsPlatform.Web.UI/Pages/SpacedStatic.cs",
            "hosts/Decasoft.DevOpsPlatform.Hosts.Web/Program.cs",
            "src/Decasoft.DevOpsPlatform.Web.UI/AuthorizationPolicies.cs",
        ];

        var offenders = FilesUsingThePolicy(sources);

        CollectionAssert.AreEquivalent(expected, offenders.ToArray());
    }

    private static IReadOnlyList<string> FilesUsingThePolicy(IEnumerable<(string RelativePath, string Source)> sources) =>
        [.. sources
            .Select(source => (Path: source.RelativePath.Replace('\\', '/'), source.Source))
            .Where(source => GlobalImport().IsMatch(source.Source)
                || (UsesThePolicy(source.Source) && !AllowedFiles.Contains(source.Path, StringComparer.Ordinal)))
            .Select(source => source.Path)];

    private static bool UsesThePolicy(string source) =>
        MemberReference().IsMatch(source)
        || PolicyValue().IsMatch(source)
        || UnquotedPolicyValue().IsMatch(source)
        || StaticImportOrAlias().IsMatch(source);

    [GeneratedRegex(@"\bAuthorizationPolicies\s*\.\s*SignedIn\b")]
    private static partial Regex MemberReference();

    [GeneratedRegex("[\"']SignedIn[\"']", RegexOptions.IgnoreCase)]
    private static partial Regex PolicyValue();

    [GeneratedRegex(@"\bPolicy\s*=\s*SignedIn\b", RegexOptions.IgnoreCase)]
    private static partial Regex UnquotedPolicyValue();

    [GeneratedRegex(@"\busing\s+(?:static\s+|\w+\s*=\s*)(?:\w+\s*(?:\.|::)\s*)*AuthorizationPolicies\b")]
    private static partial Regex StaticImportOrAlias();

    [GeneratedRegex(@"\bglobal\s+using\s+(?:static\s+|\w+\s*=\s*)(?:\w+\s*(?:\.|::)\s*)*AuthorizationPolicies\b")]
    private static partial Regex GlobalImport();
}
