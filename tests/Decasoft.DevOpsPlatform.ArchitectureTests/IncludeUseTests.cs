using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// Over the syntax of the persistence sources: <c>Include</c> and <c>ThenInclude</c> are called only inside methods named
/// <c>GetForUpdate*</c>, the loads that need a whole collection (docs/17 "Repositories and services"). A call through a
/// helper outside this assembly, or a navigation projected in full inside a read, is not seen.
/// </summary>
[TestClass]
public sealed class IncludeUseTests
{
    private static readonly string[] NoOffenders = [];

    [TestMethod]
    public void IncludeIsCalledOnlyInGetForUpdateMethods()
    {
        var sources = PersistenceSources();

        var offenders = sources.SelectMany(file => Offenders(file.Key, file.Value)).ToArray();

        Assert.IsTrue(sources.ContainsKey("ChangeRequestRepository.cs"), "The persistence sources were not found.");
        Assert.IsEmpty(offenders, $"Include outside a GetForUpdate method: {string.Join("; ", offenders)}.");
    }

    [TestMethod]
    [DataRow("public Task<R?> GetForUpdateWithVersionsAsync(int id) => db.Set<R>().AsTracking().Include(r => r.Versions).FirstOrDefaultAsync(r => r.Id == id);")]
    [DataRow("public async Task<R?> GetForUpdateAsync(int id) { var q = db.Set<R>().Include(r => r.Versions).ThenInclude(v => v.Parameters); return await q.FirstOrDefaultAsync(); }")]
    [DataRow("public Task<List<R>> ListAsync() => db.Set<R>().Where(r => r.Include).ToListAsync();")]
    public void TheCheckAcceptsIncludeInAGetForUpdateMethod(string members) =>
        CollectionAssert.AreEqual(NoOffenders, Offenders("Repository.cs", InClass(members)).ToArray());

    [TestMethod]
    [DataRow("public Task<List<R>> ListAsync() => db.Set<R>().Include(r => r.Versions).ToListAsync();")]
    [DataRow("public Task<R?> GetAsync(int id) => db.Set<R>().Include(r => r.Versions).ThenInclude(v => v.Parameters).FirstOrDefaultAsync();")]
    [DataRow("private IQueryable<R> Loaded => db.Set<R>().Include(r => r.Versions);")]
    [DataRow("public Task<R?> GetForUpdateAsync(int id) => Loaded(); private IQueryable<R> Loaded() => EntityFrameworkQueryableExtensions.Include(db.Set<R>(), r => r.Versions);")]
    public void TheCheckFindsIncludeOutsideAGetForUpdateMethod(string members) =>
        Assert.IsNotEmpty(Offenders("Repository.cs", InClass(members)).ToArray());

    private static IEnumerable<string> Offenders(string file, string source) =>
        CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => CalledName(call) is "Include" or "ThenInclude")
            .Where(call => call.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText.StartsWith("GetForUpdate", StringComparison.Ordinal) != true)
            .Select(call => $"{file}:{call.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");

    private static string? CalledName(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        IdentifierNameSyntax name => name.Identifier.ValueText,
        GenericNameSyntax generic => generic.Identifier.ValueText,
        _ => null,
    };

    private static string InClass(string members) => $"internal sealed class Repository {{ {members} }}";

    private static Dictionary<string, string> PersistenceSources()
    {
        var folder = Path.Combine(UiSources.RepositoryRoot(), "src", "Decasoft.DevOpsPlatform.Infrastructure.Persistence");
        var separator = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                && !path.Contains($"{separator}bin{separator}", StringComparison.Ordinal)
                && !path.Contains($"{separator}Migrations{separator}", StringComparison.Ordinal))
            .ToDictionary(path => Path.GetFileName(path), File.ReadAllText, StringComparer.Ordinal);
    }
}
