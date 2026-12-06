using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A write action reaches Entra ID only through IActionGuard.DemandAsync; IAuthorizer.Demand checks the token's roles
/// alone. Actions named at run time (a variable instead of AppAction.X) are not seen; RoleAuthorizer.Demand throws for those.
/// </summary>
[TestClass]
public sealed partial class WriteActionGuardTests
{
    [TestMethod]
    public void EveryWriteActionIsDemandedThroughTheGuard()
    {
        var sources = ApplicationSources().Select(File.ReadAllText).ToList();

        var guarded = sources.SelectMany(source => GuardedDemand().Matches(source)).Select(match => match.Groups["action"].Value).ToHashSet(StringComparer.Ordinal);
        var unguarded = Enum.GetValues<AppAction>().Where(AuthorizationTable.IsWrite).Select(action => action.ToString()).Where(action => !guarded.Contains(action)).ToArray();

        Assert.IsEmpty(unguarded, $"Demand these write actions with IActionGuard.DemandAsync in the service that performs them: {string.Join(", ", unguarded)}.");
    }

    [TestMethod]
    public void NoWriteActionIsDemandedThroughTheAuthorizerAlone()
    {
        var offenders = ApplicationSources()
            .SelectMany(file => RoleOnlyDemand().Matches(File.ReadAllText(file)).Select(match => (File: Path.GetFileName(file), Action: match.Groups["action"].Value)))
            .Where(found => Enum.TryParse<AppAction>(found.Action, out var action) && AuthorizationTable.IsWrite(action))
            .Select(found => $"{found.File}: {found.Action}")
            .ToArray();

        Assert.IsEmpty(offenders, $"Write actions go through IActionGuard.DemandAsync, which checks the account in Entra ID: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    [DataRow("authorizer.Demand(AppAction.RequestInventoryScan);", true)]
    [DataRow("authorizer.Demand( AppAction.RequestInventoryScan );", true)]
    [DataRow("await guard.DemandAsync(AppAction.RequestInventoryScan, ct);", false)]
    [DataRow("authorizer.Demand(AppAction.ReadInventory);", true)]
    public void TheCheckTellsTheTwoDemandsApart(string source, bool roleOnly)
    {
        Assert.AreEqual(roleOnly, RoleOnlyDemand().IsMatch(source));
        Assert.AreEqual(!roleOnly, GuardedDemand().IsMatch(source));
    }

    private static List<string> ApplicationSources()
    {
        var folder = Path.Combine(UiSources.RepositoryRoot(), "src", "Decasoft.DevOpsPlatform.Application");
        var separator = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .ToList();
        Assert.IsTrue(files.Any(file => file.EndsWith("InventoryScanRequests.cs", StringComparison.Ordinal)), "The Application sources were not found.");
        return files;
    }

    [GeneratedRegex(@"\.Demand\s*\(\s*AppAction\.(?<action>\w+)\s*\)")]
    private static partial Regex RoleOnlyDemand();

    [GeneratedRegex(@"\.DemandAsync\s*\(\s*AppAction\.(?<action>\w+)\s*,")]
    private static partial Regex GuardedDemand();
}
