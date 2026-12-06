using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// Over the Application sources, comments removed: a service file that names a write action demands it through
/// IActionGuard.DemandAsync as the first statement of the method (before any read, write or transaction), never through
/// IAuthorizer.Demand, and asks IAuthorizer.IsAllowed about it only where listed below (to show a button). An action held
/// in a variable is not seen; RoleAuthorizer.Demand throws at run time for an allowed write either way.
/// </summary>
[TestClass]
public sealed partial class WriteActionGuardTests
{
    private static readonly HashSet<(string File, string Method)> IsAllowedForWrites =
    [
        ("InventoryScanRequests.cs", "GetAccessAsync"),
    ];

    private static readonly string[] UnlistedCanAsync = ["Removals.cs: CanAsync"];

    private static readonly string[] RemovalsScan = ["Removals.cs: RequestInventoryScan"];

    private static readonly string[] WriteActions = [.. Enum.GetValues<AppAction>().Where(AuthorizationTable.IsWrite).Select(action => action.ToString())];

    [TestMethod]
    public void EveryWriteActionIsDemandedThroughTheGuardInTheFilesThatNameIt()
    {
        var sources = ServiceSources();

        var offenders = WriteActionsWithoutTheGuard(sources).ToArray();
        var demanded = sources.Values.SelectMany(source => GuardedDemand().Matches(source)).Select(match => match.Groups["action"].Value).ToHashSet(StringComparer.Ordinal);

        Assert.IsEmpty(offenders, $"Demand these with IActionGuard.DemandAsync in the same file: {string.Join(", ", offenders)}.");
        Assert.IsEmpty(WriteActions.Where(action => !demanded.Contains(action)).ToArray(), "A write action no service demands through the guard.");
    }

    [TestMethod]
    public void NoWriteActionIsDemandedThroughTheAuthorizerAlone()
    {
        var offenders = ServiceSources()
            .SelectMany(file => RoleOnlyDemand().Matches(file.Value)
                .Where(match => WriteActions.Contains(match.Groups["action"].Value))
                .Select(match => $"{file.Key}: {match.Groups["action"].Value}"))
            .ToArray();

        Assert.IsEmpty(offenders, $"Write actions go through IActionGuard.DemandAsync, which checks the account in Entra ID: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    public void IsAllowedIsAskedAboutAWriteOnlyWhereListed()
    {
        var offenders = ServiceSources().SelectMany(file => UnlistedIsAllowed(file.Key, file.Value)).ToArray();

        Assert.IsEmpty(offenders, $"IsAllowed skips the Entra check: use it for a write only to show a control, and list the method here: {string.Join(", ", offenders)}.");
    }

    // The guard may revoke and save: it runs before anything else the method does, so outside any transaction.
    [TestMethod]
    public void TheGuardIsTheFirstStatementOfEveryMethodThatDemandsAWrite()
    {
        var offenders = ServiceSources().SelectMany(file => GuardsNotFirst(file.Key, file.Value)).ToArray();

        Assert.IsEmpty(offenders, $"Make the guard the method's first statement: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    [DataRow("authorizer.Demand(AppAction.RequestInventoryScan);", "Demand")]
    [DataRow("authorizer.Demand( AppAction.RequestInventoryScan );", "Demand")]
    [DataRow("await guard.DemandAsync(AppAction.RequestInventoryScan, ct);", "Guard")]
    [DataRow("// await guard.DemandAsync(AppAction.RequestInventoryScan, ct);", "None")]
    [DataRow("/* await guard.DemandAsync(AppAction.RequestInventoryScan, ct); */", "None")]
    [DataRow("var shown = authorizer.IsAllowed(AppAction.RequestInventoryScan);", "IsAllowed")]
    public void TheCheckTellsTheCallsApartAndIgnoresComments(string source, string expected)
    {
        var code = WithoutComments(source);

        var found = GuardedDemand().IsMatch(code) ? "Guard" : RoleOnlyDemand().IsMatch(code) ? "Demand" : IsAllowedCall().IsMatch(code) ? "IsAllowed" : "None";

        Assert.AreEqual(expected, found);
    }

    [TestMethod]
    public void TheCheckFindsAWriteNamedWithoutTheGuardAnUnlistedIsAllowedAndAGuardThatIsNotFirst()
    {
        const string source = """
            public sealed class Removals(IAuthorizer authorizer, IActionGuard guard, IUnitOfWork unitOfWork)
            {
                public Task<bool> CanAsync() => Task.FromResult(authorizer.IsAllowed(AppAction.RequestInventoryScan));

                public async Task RunAsync(CancellationToken cancellationToken)
                {
                    await unitOfWork.ExecuteInTransactionAsync(async ct => await guard.DemandAsync(AppAction.RequestInventoryScan, ct), cancellationToken);
                }
            }
            """;
        var unguarded = new Dictionary<string, string> { ["Removals.cs"] = "public Task RunAsync() { trigger.Fire(AppAction.RequestInventoryScan); }" };

        CollectionAssert.AreEqual(UnlistedCanAsync, UnlistedIsAllowed("Removals.cs", source).ToArray());
        CollectionAssert.AreEqual(RemovalsScan, GuardsNotFirst("Removals.cs", source).ToArray());
        CollectionAssert.AreEqual(RemovalsScan, WriteActionsWithoutTheGuard(unguarded).ToArray());
    }

    private static IEnumerable<string> WriteActionsWithoutTheGuard(IReadOnlyDictionary<string, string> sources) =>
        sources.SelectMany(file => WriteActions
            .Where(action => Regex.IsMatch(file.Value, $@"\bAppAction\.{action}\b"))
            .Where(action => !GuardedDemand().Matches(file.Value).Any(match => match.Groups["action"].Value == action))
            .Select(action => $"{file.Key}: {action}"));

    private static IEnumerable<string> UnlistedIsAllowed(string file, string source) =>
        IsAllowedCall().Matches(source)
            .Where(match => WriteActions.Contains(match.Groups["action"].Value))
            .Select(match => EnclosingMethod(source, match.Index))
            .Where(method => !IsAllowedForWrites.Contains((file, method)))
            .Select(method => $"{file}: {method}");

    private static IEnumerable<string> GuardsNotFirst(string file, string source) =>
        GuardedDemand().Matches(source)
            .Where(match => WriteActions.Contains(match.Groups["action"].Value))
            .Where(match => !FirstStatement().IsMatch(source[..match.Index]))
            .Select(match => $"{file}: {match.Groups["action"].Value}");

    private static string EnclosingMethod(string source, int index) =>
        MethodHeader().Matches(source[..index]).LastOrDefault()?.Groups["name"].Value ?? "(no method)";

    private static Dictionary<string, string> ServiceSources()
    {
        var folder = Path.Combine(UiSources.RepositoryRoot(), "src", "Decasoft.DevOpsPlatform.Application");
        var separator = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{separator}Security{separator}", StringComparison.Ordinal))
            .ToDictionary(file => Path.GetFileName(file), file => WithoutComments(File.ReadAllText(file)), StringComparer.Ordinal);
        Assert.IsTrue(files.ContainsKey("InventoryScanRequests.cs"), "The Application sources were not found.");
        return files;
    }

    private static string WithoutComments(string source) => Comment().Replace(source, string.Empty);

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"\.Demand\s*\(\s*AppAction\.(?<action>\w+)\s*\)")]
    private static partial Regex RoleOnlyDemand();

    [GeneratedRegex(@"\.DemandAsync\s*\(\s*AppAction\.(?<action>\w+)\s*,")]
    private static partial Regex GuardedDemand();

    [GeneratedRegex(@"\.IsAllowed\s*\(\s*AppAction\.(?<action>\w+)\s*\)")]
    private static partial Regex IsAllowedCall();

    // What comes before the call ends with a method's opening brace and "await <field>": nothing ran before it.
    [GeneratedRegex(@"\)\s*\{\s*await\s+\w+$")]
    private static partial Regex FirstStatement();

    [GeneratedRegex(@"\b(?:public|internal|private|protected)\s[^;{}=]*?\b(?<name>\w+)\s*\(")]
    private static partial Regex MethodHeader();
}
