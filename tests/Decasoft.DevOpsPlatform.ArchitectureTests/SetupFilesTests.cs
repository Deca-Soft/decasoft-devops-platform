using System.Net;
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

    // Documentation placeholders, and Microsoft's own service hosts the guide links to.
    private static readonly string[] AllowedDomains = ["contoso.com", "example.com", "microsoft.com", "microsoftonline.com"];

    // The same in every tenant: https://learn.microsoft.com/graph/permissions-reference
    private static readonly Dictionary<string, Guid> MicrosoftGraphIds = new(StringComparer.Ordinal)
    {
        ["Microsoft Graph application ID"] = Guid.Parse("00000003-0000-0000-c000-000000000000"),
        ["Microsoft Graph delegated permission openid"] = Guid.Parse("37f7f235-527c-4136-accd-4a02d197296e"),
        ["Microsoft Graph delegated permission profile"] = Guid.Parse("14dad69e-099b-42c9-810b-d002981feec1"),
    };

    // Set-InternalApiRegistration.ps1: Azure CLI's client ID (the same in every tenant) and the fixed ids it creates.
    private static readonly Dictionary<string, Guid> InternalApiIds = new(StringComparer.Ordinal)
    {
        ["Azure CLI client ID"] = Guid.Parse("04b07795-8ddb-461a-bbee-02f9e1bf7b46"),
        ["App role Agents.CatalogCaller"] = Guid.Parse("5d0f8a62-2c4e-4b7a-9f13-6e8d2a7c4b91"),
        ["Scope Agents.DevCaller"] = Guid.Parse("8a3e6c15-7d2b-4f90-b4a8-1c5e9d7f2a63"),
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
    [DataRow("%7Baaaaaaaa-1111-2222-3333-bbbbbbbbbbbb%7D")]
    [DataRow("/subscriptions%2Faaaaaaaa-1111-2222-3333-bbbbbbbbbbbb%2F")]
    [DataRow("rg-aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb")]
    [DataRow("aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb-old")]
    [DataRow("tenantIdaaaaaaaa-1111-2222-3333-bbbbbbbbbbbb")]
    [DataRow("kv_aaaaaaaa_1111_2222_3333_bbbbbbbbbbbb")]
    public void TheCheckFindsAGuidInAnyForm(string text) => Assert.HasCount(1, ForeignGuids(text));

    [TestMethod]
    public void TheGuideAndTheScriptNameNoRealTenantDomainOrAppServiceHost()
    {
        var offenders = SetupFiles()
            .SelectMany(file => RealHosts(File.ReadAllText(file)).Select(host => $"{Path.GetRelativePath(UiSources.RepositoryRoot(), file)}: {host}"))
            .ToArray();

        Assert.IsEmpty(offenders, $"Use <tenant>.onmicrosoft.com, <app-name>.azurewebsites.net, contoso.com or example.com: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    [DataRow("sign in as admin@contoso.onmicrosoft.com")]
    [DataRow("user@Contoso.OnMicrosoft.com")]
    [DataRow("https://devopsapp-prod.azurewebsites.net/signin-oidc")]
    [DataRow("devopsapp-prod.scm.azurewebsites.net")]
    [DataRow("ask admin@decasoft.com")]
    [DataRow("it.ops@acme-industries.com.ar")]
    [DataRow("sign in as Sebastian.Rojo@Fabrikam-Corp.io first")]
    [DataRow("https://devops.decasoft.com/signin-oidc")]
    [DataRow("open portal.decasoft.es and sign in")]
    public void TheCheckFindsARealHost(string text) => Assert.HasCount(1, RealHosts(text));

    [TestMethod]
    public void TheCheckAcceptsTheHostPlaceholders()
    {
        const string text = "<tenant>.onmicrosoft.com https://<app-name>.azurewebsites.net/signin-oidc <app-name>.scm.azurewebsites.net *.azurewebsites.net "
            + "admin@contoso.com user@example.com admin@<company>.com https://app.contoso.com/signin-oidc https://app.example.com "
            + "https://localhost:5001 https://127.0.0.1 https://host[:port] api://AzureADTokenExchange --body '@first-admin.json' "
            + "ASP.NET Core appsettings.Development.json";

        Assert.IsEmpty(RealHosts(text));
    }

    [TestMethod]
    public void TheCheckAcceptsMicrosoftServiceHosts()
    {
        const string text = "https://learn.microsoft.com/entra https://entra.microsoft.com https://graph.microsoft.com/v1.0 https://login.microsoftonline.com/<tenant-id>/v2.0";

        Assert.IsEmpty(RealHosts(text));
    }

    [TestMethod]
    public void TheGuideShowsEachFixedIdOnItsOwnRolesRow()
    {
        var lines = File.ReadAllLines(Path.Combine(UiSources.RepositoryRoot(), Guide));

        foreach (var (value, id) in FixedRoleIds)
        {
            var rows = lines.Where(line => line.StartsWith($"| `{value}` |", StringComparison.Ordinal)).ToArray();
            Assert.HasCount(1, rows, $"The role table has no single row for {value}.");
            CollectionAssert.AreEquivalent(new[] { id }, GuidsIn(rows[0]), $"The {value} row must carry {value}'s id and no other: {rows[0]}");
        }
    }

    [TestMethod]
    public void TheFirstAdminStepAssignsTheAdminRoleId()
    {
        var guide = File.ReadAllText(Path.Combine(UiSources.RepositoryRoot(), Guide));
        var start = guide.IndexOf("\n## 5.", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, "Step 5 was not found.");
        var end = guide.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        var step = guide[start..(end < 0 ? guide.Length : end)];

        CollectionAssert.AreEquivalent(new[] { FixedRoleIds[AppRoles.Admin] }, GuidsIn(step).Distinct().ToArray(), "Step 5 makes the first person Admin.");
    }

    [TestMethod]
    public void TheCheckAcceptsTheFixedRoleIdsAndPlaceholders()
    {
        var text = string.Join("\n", FixedRoleIds.Values.Concat(MicrosoftGraphIds.Values).Select(id => id.ToString().ToUpperInvariant())) + "\n--AzureAd:TenantId=<tenant-id> sha256 3f2b8c1e4d5a4b6c9e7f0a1b2c3d4e5f6a7b8c9d";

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
            .Where(value => !FixedRoleIds.ContainsValue(Guid.Parse(value.Replace('_', '-')))
                && !MicrosoftGraphIds.ContainsValue(Guid.Parse(value.Replace('_', '-')))
                && !InternalApiIds.ContainsValue(Guid.Parse(value.Replace('_', '-'))))];

    private static Guid[] GuidsIn(string text) => [.. GuidPattern().Matches(text).Select(match => Guid.Parse(match.Value.Replace('_', '-')))];

    private static List<string> RealHosts(string text) =>
        [.. HostPattern().Matches(text)
            .Select(match => match.Groups["host"].Value)
            .Where(host => !IsPlaceholderOrAllowed(host))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    private static bool IsPlaceholderOrAllowed(string host) =>
        host.Contains('<', StringComparison.Ordinal)
        || !host.Contains('.', StringComparison.Ordinal)
        || IPAddress.TryParse(host, out _)
        || AllowedDomains.Any(domain => host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith($".{domain}", StringComparison.OrdinalIgnoreCase));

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

    // The dashed or underscored form is found whatever surrounds it (%7B, rg-, -old, tenantId); the bare 32-digit form
    // only as a whole hex run, since a longer one is a hash.
    [GeneratedRegex(@"[0-9A-Fa-f]{8}[-_][0-9A-Fa-f]{4}[-_][0-9A-Fa-f]{4}[-_][0-9A-Fa-f]{4}[-_][0-9A-Fa-f]{12}|(?<![0-9A-Fa-f])[0-9A-Fa-f]{32}(?![0-9A-Fa-f])", RegexOptions.CultureInvariant)]
    private static partial Regex GuidPattern();

    // An email's domain, a URL's host, or a bare host name ending in a common top-level domain. The bare form takes the
    // top-level domain in lower case only, so ASP.NET is not a host.
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@(?<host>[A-Za-z0-9<>._-]+\.[A-Za-z]{2,})|[A-Za-z][A-Za-z0-9+.-]*://(?<host>[^/\s:'""`)\]\[?#]+)|(?<![\w.@/<>*-])(?<host>(?:[A-Za-z0-9-]+\.)+(?:com|net|org|io|dev|app|cloud|es|ar|cl|mx|co|uk|de|eu))(?![\w-])", RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();

    private sealed record ScriptRole(Guid Id, string Value, string DisplayName, string Description, string[] MemberTypes);

    // The scanner's time budget is for requests; a slow CI agent must not turn a file into "scan incomplete".
    private sealed class StoppedClock : TimeProvider
    {
        public override long GetTimestamp() => 0;
    }
}
