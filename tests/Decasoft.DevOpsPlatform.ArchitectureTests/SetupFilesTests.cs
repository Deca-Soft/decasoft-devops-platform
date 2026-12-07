using System.Text.Json;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>The setup guide and script are read by people in other tenants: they carry the fixed role ids and nothing of ours.</summary>
[TestClass]
public sealed partial class SetupFilesTests
{
    private const string Guide = "docs/24-setup.md";
    private const string ScriptFolder = "tools/setup";
    private const string RoleFile = "tools/setup/app-roles.json";

    private static readonly Dictionary<string, Guid> FixedRoleIds = new(StringComparer.Ordinal)
    {
        [AppRoles.Requester] = Guid.Parse("50950409-54b6-42b4-9f8f-bc608e6ff088"),
        [AppRoles.Approver] = Guid.Parse("35470d90-76c5-42b4-b765-4fb4d22f5044"),
        [AppRoles.BackupApprover] = Guid.Parse("58ee4846-daeb-4656-aac5-a07350c342ec"),
        [AppRoles.Viewer] = Guid.Parse("7d2afccf-8f9c-48ee-bace-60e80230c8af"),
        [AppRoles.Admin] = Guid.Parse("8b8590fa-3241-4545-a45f-aa617291d8db"),
    };

    [TestMethod]
    public void TheScriptDefinesExactlyTheAppRolesTheCodeChecks()
    {
        var roles = ScriptRoles();
        var authorizedRoles = AuthorizationTable.Rows.Values.SelectMany(set => set).Distinct(StringComparer.Ordinal);

        CollectionAssert.AreEquivalent(AppRoles.All.ToArray(), roles.Select(role => role.Value).ToArray(), "Role values compare case-sensitively in the token's roles claim.");
        Assert.IsEmpty(authorizedRoles.Except(roles.Select(role => role.Value), StringComparer.Ordinal), "RoleAuthorizer checks a role the script would not create.");
        Assert.IsTrue(roles.All(role => role.MemberTypes.SequenceEqual(["User"])), "App roles are for people, not applications.");
        Assert.IsTrue(roles.All(role => role.DisplayName.Length > 0 && role.Description.Length > 0), "Entra refuses an app role without a display name or description.");
    }

    [TestMethod]
    public void EachRoleKeepsItsFixedId()
    {
        var roles = ScriptRoles();

        CollectionAssert.AreEquivalent(
            FixedRoleIds.Select(pair => $"{pair.Key}={pair.Value}").ToArray(),
            roles.Select(role => $"{role.Value}={role.Id}").ToArray());
    }

    [TestMethod]
    public void TheGuideAndTheScriptHoldNoGuidButTheFixedRoleIds()
    {
        var files = SetupFiles();

        var offenders = files
            .SelectMany(file => ForeignGuids(File.ReadAllText(file)).Select(guid => $"{Path.GetRelativePath(UiSources.RepositoryRoot(), file)}: {guid}"))
            .ToArray();

        Assert.IsEmpty(offenders, $"Use a placeholder such as <tenant-id>; a tenant, client or object ID of a real tenant must not be published: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    [DataRow("--Azure:TenantId=aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb")]
    [DataRow("\"ClientId\": \"AAAAAAAA-1111-2222-3333-BBBBBBBBBBBB\"")]
    [DataRow("{aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb}")]
    [DataRow("https://graph.microsoft.com/v1.0/servicePrincipals/aaaaaaaa111122223333bbbbbbbbbbbb")]
    [DataRow("00000000-0000-0000-0000-000000000000")]
    public void TheCheckFindsAGuidInAnyForm(string text) => Assert.HasCount(1, ForeignGuids(text));

    [TestMethod]
    public void TheCheckAcceptsTheFixedRoleIdsAndPlaceholders()
    {
        var text = string.Join("\n", FixedRoleIds.Values.Select(id => id.ToString().ToUpperInvariant())) + "\n--AzureAd:TenantId=<tenant-id> sha256 3f2b8c1e4d5a4b6c9e7f0a1b2c3d4e5f6a7b8c9d";

        Assert.IsEmpty(ForeignGuids(text));
    }

    [TestMethod]
    public void TheGuideAndTheScriptHoldNoSecret()
    {
        var scanner = new SecretScanner(CanarySet.None, new StoppedClock());

        var offenders = SetupFiles()
            .Select(file => (File: Path.GetRelativePath(UiSources.RepositoryRoot(), file), Text: File.ReadAllText(file)))
            .SelectMany(file => scanner.Scan(file.Text).Hits.Select(hit => $"{file.File} line {LineOf(file.Text, hit.Start)}: {hit.Kind}"))
            .ToArray();

        Assert.IsEmpty(offenders, $"The secret scanner flags: {string.Join("; ", offenders)}.");
    }

    private static int LineOf(string text, int offset) => text.AsSpan(0, Math.Min(offset, text.Length)).Count('\n') + 1;

    private static List<string> ForeignGuids(string text) =>
        [.. GuidPattern().Matches(text)
            .Select(match => match.Value)
            .Where(value => !FixedRoleIds.ContainsValue(Guid.Parse(value)))];

    private static List<string> SetupFiles()
    {
        var root = UiSources.RepositoryRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, ScriptFolder), "*", SearchOption.AllDirectories).Prepend(Path.Combine(root, Guide)).ToList();
        Assert.IsTrue(File.Exists(files[0]), $"{Guide} was not found.");
        Assert.IsTrue(files.Any(file => file.EndsWith(".ps1", StringComparison.Ordinal)), $"The setup script under {ScriptFolder} was not found.");
        return files;
    }

    private static List<ScriptRole> ScriptRoles()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(UiSources.RepositoryRoot(), RoleFile)));
        var roles = json.RootElement.EnumerateArray()
            .Select(role => new ScriptRole(
                role.GetProperty("id").GetGuid(),
                role.GetProperty("value").GetString() ?? string.Empty,
                role.GetProperty("displayName").GetString() ?? string.Empty,
                role.GetProperty("description").GetString() ?? string.Empty,
                [.. role.GetProperty("allowedMemberTypes").EnumerateArray().Select(type => type.GetString() ?? string.Empty)]))
            .ToList();
        Assert.HasCount(roles.Select(role => role.Id).Distinct().Count(), roles, "Two roles share an id.");
        return roles;
    }

    // Dashed (with or without braces) and 32-digit forms; a longer hex run such as a hash is not a GUID.
    [GeneratedRegex(@"(?<![0-9A-Fa-f-])(?:[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}|[0-9A-Fa-f]{32})(?![0-9A-Fa-f-])", RegexOptions.CultureInvariant)]
    private static partial Regex GuidPattern();

    private sealed record ScriptRole(Guid Id, string Value, string DisplayName, string Description, string[] MemberTypes);

    // The scanner's time budget is for requests; a slow CI agent must not turn a file into "scan incomplete".
    private sealed class StoppedClock : TimeProvider
    {
        public override long GetTimestamp() => 0;
    }
}
