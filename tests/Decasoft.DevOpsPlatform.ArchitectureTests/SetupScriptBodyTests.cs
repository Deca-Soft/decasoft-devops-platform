using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// Runs tools/setup/Set-AppRegistration.ps1 in pwsh with Azure CLI replaced by a stub, and reads the Graph bodies it would
/// send. Nothing reaches Azure: the stub answers every az call and records the calls and the az rest bodies.
/// </summary>
[TestClass]
public sealed class SetupScriptBodyTests
{
    private const string TenantId = "11111111-2222-3333-4444-555555555555";
    private const string ObjectId = "66666666-7777-8888-9999-000000000000";
    private const string AppId = "77777777-8888-9999-0000-111111111111";
    private const string PrincipalId = "88888888-9999-0000-1111-222222222222";
    private const string OtherRoleId = "99999999-aaaa-bbbb-cccc-dddddddddddd";
    private const string Tag = "DevopsApp";
    private const string LogoutUrl = "https://localhost/signout-oidc";
    private const string GraphAppId = "00000003-0000-0000-c000-000000000000";
    private const string OpenIdScopeId = "37f7f235-527c-4136-accd-4a02d197296e";
    private const string ProfileScopeId = "14dad69e-099b-42c9-810b-d002981feec1";
    private const string UserReadScopeId = "e1fe6dd8-ba31-4d61-89e7-88639da4683d";
    private static readonly string[] HostedRedirectUris = ["https://app.example.com/signin-oidc", "https://app.example.com/signout-callback-oidc"];
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(2);
    private static readonly string[] UserOnly = ["User"];
    private static readonly string[] LocalRedirectUris = ["https://localhost/signin-oidc", "https://localhost/signout-callback-oidc"];
    private static readonly string[] IntegratedAppTag = ["WindowsAzureActiveDirectoryIntegratedApp"];

    [TestMethod]
    public async Task CreatingTheRegistrationSendsTheRolesAndRedirectUrisAsArrays()
    {
        var run = await RunAsync(apps: "[]", principals: "[]");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        var app = run.Single("POST", "/applications");
        AssertTheFiveRoles(app.GetProperty("appRoles"));
        AssertStrings(LocalRedirectUris, app.GetProperty("web").GetProperty("redirectUris"));
        var principal = run.Single("POST", "/servicePrincipals");
        Assert.AreEqual(AppId, principal.GetProperty("appId").GetString());
        Assert.AreEqual(JsonValueKind.Array, principal.GetProperty("tags").ValueKind);
    }

    [TestMethod]
    public async Task ANewRegistrationIsTaggedAndItsServicePrincipalRequiresAssignment()
    {
        var run = await RunAsync(apps: "[]", principals: "[]");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        AssertStrings([Tag], run.Single("POST", "/applications").GetProperty("tags"));
        Assert.IsTrue(run.Single("POST", "/servicePrincipals").GetProperty("appRoleAssignmentRequired").GetBoolean(), "Without it, anyone in the tenant can sign in.");
    }

    [TestMethod]
    public async Task UpdatingTheRegistrationSendsTheRolesAndRedirectUrisAsArrays()
    {
        var roles = ScriptRoles().Where(role => role.GetProperty("value").GetString() != "Viewer").Select(role => Role(role)).ToArray();
        var run = await RunAsync(apps: App(roles, ["https://localhost/signin-oidc"]), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        AssertTheFiveRoles(run.Single("PATCH", $"/applications/{ObjectId}", body => body.TryGetProperty("appRoles", out _)).GetProperty("appRoles"));
        AssertStrings(LocalRedirectUris, run.Single("PATCH", $"/applications/{ObjectId}", body => body.TryGetProperty("web", out _)).GetProperty("web").GetProperty("redirectUris"));
    }

    [TestMethod]
    public async Task ARegistrationAlreadyInPlaceIsLeftAloneAndReportsNoChanges()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, run.Output);
        Assert.Contains("No changes.", run.Output);
    }

    [TestMethod]
    public async Task AClientIdThatIsNotFoundStopsTheScriptInsteadOfCreatingARegistration()
    {
        var run = await RunAsync(apps: "[]", principals: "[]", arguments: $"-ClientId '{AppId}'");

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, "A registration was created although -ClientId named one that does not exist.");
        Assert.Contains($"No app registration has client ID {AppId}", run.Output);
    }

    [TestMethod]
    public async Task AnUntaggedRegistrationFoundByNameIsNotTouched()
    {
        var run = await RunAsync(apps: App(AllRoles(), ["https://localhost/signin-oidc"], tags: []), principals: Principals(assignmentRequired: false));

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, "The script changed a registration it did not create, found only by its name.");
        Assert.Contains("-ClientId", run.Output);
        Assert.Contains(AppId, run.Output);
    }

    [TestMethod]
    public async Task AnUntaggedRegistrationNamedByClientIdGetsTheTagAndKeepsItsOtherTags()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, tags: ["HideApp"]), principals: Principals(), arguments: $"-ClientId '{AppId}'");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        AssertStrings(["HideApp", Tag], run.Single("PATCH", $"/applications/{ObjectId}").GetProperty("tags"));
    }

    [TestMethod]
    public async Task ANonInteractiveRunWithoutConfirmFalseChangesNothing()
    {
        var run = await RunAsync(apps: "[]", principals: "[]", confirm: false);

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, "ConfirmImpact High must ask before a change; a run that cannot ask must not change anything.");
    }

    [TestMethod]
    [DataRow("isEnabled")]
    [DataRow("allowedMemberTypes")]
    [DataRow("value")]
    public async Task ARoleChangedByHandUnderItsFixedIdIsAConflictAndNothingChanges(string field)
    {
        var run = await RunAsync(apps: App(AllRoles(changed: field), ["https://localhost/signin-oidc"]), principals: Principals(assignmentRequired: false));

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, run.Output);
        Assert.Contains("Conflict:", run.Output);
        Assert.Contains("-ApplyRoleChanges", run.Output);
    }

    [TestMethod]
    [DataRow("isEnabled")]
    [DataRow("allowedMemberTypes")]
    [DataRow("value")]
    public async Task ApplyRoleChangesSetsARoleChangedByHandBack(string field)
    {
        var run = await RunAsync(apps: App(AllRoles(changed: field), LocalRedirectUris), principals: Principals(), arguments: "-ApplyRoleChanges");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        AssertTheFiveRoles(run.Single("PATCH", $"/applications/{ObjectId}").GetProperty("appRoles"));
    }

    [TestMethod]
    public async Task ALogoutUrlSetByHandIsLeftAloneAndNoted()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, logoutUrl: "https://localhost/custom-logout"), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, run.Output);
        Assert.Contains("https://localhost/custom-logout", run.Output);
        Assert.Contains("No changes.", run.Output);
    }

    [TestMethod]
    public async Task AnEmptyLogoutUrlIsSetFromTheBaseUrl()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, logoutUrl: null), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.AreEqual(LogoutUrl, run.Single("PATCH", $"/applications/{ObjectId}").GetProperty("web").GetProperty("logoutUrl").GetString());
    }

    [TestMethod]
    public async Task AnExistingServicePrincipalIsMadeToRequireAssignment()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris), principals: Principals(assignmentRequired: false));

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.IsTrue(run.Single("PATCH", $"/servicePrincipals/{PrincipalId}").GetProperty("appRoleAssignmentRequired").GetBoolean());
    }

    [TestMethod]
    [DataRow("x&calc")]
    [DataRow("x|calc")]
    [DataRow("x^y")]
    [DataRow("x%PATH%")]
    [DataRow("x<y")]
    [DataRow("x\"y")]
    [DataRow("x\ny")]
    public async Task ADisplayNameCmdCouldMisreadIsRefusedBeforeAzRuns(string name)
    {
        var run = await RunAsync(apps: "[]", principals: "[]", arguments: $"-DisplayName '{name.Replace("'", "''", StringComparison.Ordinal)}'");

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.AzCalls, "az.cmd passes the name through cmd, where & and | start another command.");
    }

    [TestMethod]
    public async Task ADisplayNameOfLettersDigitsSpacesDashesUnderscoresAndDotsIsAccepted()
    {
        var run = await RunAsync(apps: "[]", principals: "[]", arguments: "-DisplayName 'DevopsApp prod_2.1-a'");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.AreEqual("DevopsApp prod_2.1-a", run.Single("POST", "/applications").GetProperty("displayName").GetString());
    }

    [TestMethod]
    public async Task LocalhostAndAHostedUrlInOneRegistrationAreRefused()
    {
        var run = await RunAsync(apps: "[]", principals: "[]", arguments: "-RedirectBaseUrl https://localhost, https://app.example.com");

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, "Development redirect URIs must stay out of a hosted environment's registration.");
    }

    [TestMethod]
    public async Task AHostedUrlOnARegistrationThatHasLocalhostRedirectsIsRefused()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris), principals: Principals(assignmentRequired: false), arguments: "-RedirectBaseUrl https://app.example.com");

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, "A rerun added a hosted URL to a registration that holds development redirect URIs.");
    }

    [TestMethod]
    public async Task TheLocalhostDefaultOnARegistrationThatHasHostedRedirectsIsRefused()
    {
        var run = await RunAsync(apps: App(AllRoles(), HostedRedirectUris), principals: Principals(assignmentRequired: false));

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, "A rerun without -RedirectBaseUrl added localhost to a hosted environment's registration.");
    }

    [TestMethod]
    public async Task AHostedRegistrationRerunWithItsOwnUrlReportsNoChanges()
    {
        var run = await RunAsync(apps: App(AllRoles(), HostedRedirectUris, logoutUrl: "https://app.example.com/signout-oidc"), principals: Principals(), arguments: "-RedirectBaseUrl https://app.example.com");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, run.Output);
    }

    [TestMethod]
    public async Task ANewRegistrationDeclaresExactlyOpenIdAndProfileOnGraph()
    {
        var run = await RunAsync(apps: "[]", principals: "[]");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        AssertSignInScopesOnly(run.Single("POST", "/applications").GetProperty("requiredResourceAccess"));
    }

    [TestMethod]
    public async Task ARegistrationWithoutThePermissionsGetsExactlyOpenIdAndProfileOnGraph()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, requiredResourceAccess: []), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        AssertSignInScopesOnly(run.Single("PATCH", $"/applications/{ObjectId}").GetProperty("requiredResourceAccess"));
    }

    [TestMethod]
    public async Task APermissionAddedByHandIsKeptAndNoted()
    {
        object[] access =
        [
            new { resourceAppId = GraphAppId, resourceAccess = new object[] { new { id = UserReadScopeId, type = "Scope" } } },
        ];
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, requiredResourceAccess: access), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        var graph = run.Single("PATCH", $"/applications/{ObjectId}").GetProperty("requiredResourceAccess").EnumerateArray().Single();
        CollectionAssert.AreEquivalent(
            new[] { UserReadScopeId, OpenIdScopeId, ProfileScopeId },
            graph.GetProperty("resourceAccess").EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToArray());
        Assert.Contains(UserReadScopeId, run.Output);
    }

    [TestMethod]
    public async Task AHostedRegistrationGetsItsOwnRedirectAndLogoutUrls()
    {
        var run = await RunAsync(apps: "[]", principals: "[]", arguments: "-DisplayName 'DevopsApp-hosted' -RedirectBaseUrl https://app.example.com");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        var web = run.Single("POST", "/applications").GetProperty("web");
        AssertStrings(["https://app.example.com/signin-oidc", "https://app.example.com/signout-callback-oidc"], web.GetProperty("redirectUris"));
        Assert.AreEqual("https://app.example.com/signout-oidc", web.GetProperty("logoutUrl").GetString());
    }

    // PowerShell's equality and containment operators use the invariant culture, which ignores invisible and control
    // characters (U+00AD, U+200B, U+FEFF and NUL among them) and treats canonically equivalent forms as equal.
    [TestMethod]
    [DataRow(0x00AD)]
    [DataRow(0x200B)]
    [DataRow(0xFEFF)]
    [DataRow(0x0000)]
    public async Task ARoleValueThatDiffersOnlyByAnInvisibleCharacterIsAConflict(int invisible)
    {
        var run = await RunAsync(apps: App(AllRoles(appendTo: "value", appended: (char)invisible), LocalRedirectUris), principals: Principals());

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, run.Output);
        Assert.Contains("Conflict:", run.Output);
        Assert.Contains($"value 'Admin{Escaped(invisible)}'", run.Output);
    }

    [TestMethod]
    [DataRow("value", 0x00AD, true)]
    [DataRow("allowedMemberTypes", 0x00AD, true)]
    [DataRow("displayName", 0x200B, true)]
    [DataRow("description", 0xFEFF, true)]
    [DataRow("displayName", 0x200B, false)]
    [DataRow("description", 0xFEFF, false)]
    public async Task ARoleFieldThatDiffersOnlyByAnInvisibleCharacterIsSetBack(string field, int invisible, bool applyRoleChanges)
    {
        var run = await RunAsync(apps: App(AllRoles(appendTo: field, appended: (char)invisible), LocalRedirectUris), principals: Principals(), arguments: applyRoleChanges ? "-ApplyRoleChanges" : string.Empty);

        Assert.AreEqual(0, run.ExitCode, run.Output);
        var roles = run.Single("PATCH", $"/applications/{ObjectId}").GetProperty("appRoles");
        AssertTheFiveRoles(roles);
        var admin = ScriptRoles().Single(role => role.GetProperty("value").GetString() == "Admin");
        var sent = roles.EnumerateArray().Single(role => role.GetProperty("id").GetString() == admin.GetProperty("id").GetString());
        Assert.AreEqual(admin.GetProperty("displayName").GetString(), sent.GetProperty("displayName").GetString());
        Assert.AreEqual(admin.GetProperty("description").GetString(), sent.GetProperty("description").GetString());
    }

    [TestMethod]
    [DataRow(0x200B)]
    [DataRow(0x00AD)]
    [DataRow(0xFEFF)]
    [DataRow(0x0000)]
    public async Task ARedirectUriThatDiffersOnlyByAnInvisibleCharacterIsAddedAgainAndTheOtherNoted(int invisible)
    {
        var handEdited = LocalRedirectUris[0] + (char)invisible;

        var run = await RunAsync(apps: App(AllRoles(), [handEdited, LocalRedirectUris[1]]), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        AssertStrings([handEdited, .. LocalRedirectUris], run.Single("PATCH", $"/applications/{ObjectId}").GetProperty("web").GetProperty("redirectUris"));
        Assert.Contains($"Redirect URI {LocalRedirectUris[0]}{Escaped(invisible)} is not in -RedirectBaseUrl; left as it is.", run.Output);
    }

    [TestMethod]
    public async Task ALogoutUrlThatDiffersOnlyByAnInvisibleCharacterIsNoted()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, logoutUrl: LogoutUrl + (char)0x200B), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, run.Output);
        Assert.Contains($"The front-channel logout URL is {LogoutUrl}{Escaped(0x200B)}, not {LogoutUrl}", run.Output);
    }

    // A second role that looks the same in the portal invites assigning people to the wrong one, who then lose access.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ARoleWhoseValueDiffersOnlyByAnInvisibleCharacterUnderAnotherIdStopsTheScript(bool applyRoleChanges)
    {
        var roles = ScriptRoles()
            .Where(role => role.GetProperty("value").GetString() != "Admin")
            .Select(role => Role(role))
            .Append(HandMadeRole(OtherRoleId, "Admin" + (char)0x00AD))
            .ToArray();

        var run = await RunAsync(apps: App(roles, LocalRedirectUris), principals: Principals(), arguments: applyRoleChanges ? "-ApplyRoleChanges" : string.Empty);

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, "A fixed-id Admin was added next to a role that looks the same.");
        Assert.Contains($"Conflict: Role 'Admin{Escaped(0x00AD)}' (id {OtherRoleId}) looks like DevopsApp's role 'Admin'", run.Output);
        Assert.Contains("rename or delete that role", run.Output);
    }

    [TestMethod]
    public async Task ARoleThatIsNotDevopsAppsIsKeptAndNotedWithItsInvisibleCharacterEscaped()
    {
        var roles = AllRoles().Append(HandMadeRole(OtherRoleId, "Auditor" + (char)0x200B)).ToArray();

        var run = await RunAsync(apps: App(roles, LocalRedirectUris), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, run.Output);
        Assert.Contains($"Role 'Auditor{Escaped(0x200B)}' is not one of DevopsApp's roles", run.Output);
    }

    [TestMethod]
    [DataRow(0x200B)]
    [DataRow(0x00AD)]
    public async Task ATagThatDiffersOnlyByAnInvisibleCharacterDoesNotMarkTheRegistrationAsDevopsApps(int invisible)
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, tags: [Tag + (char)invisible]), principals: Principals());

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, "The script changed a registration whose tag only looks like DevopsApp.");
        Assert.Contains("-ClientId", run.Output);
    }

    [TestMethod]
    public async Task ARegistrationNamedByClientIdWithATagThatDiffersOnlyByAnInvisibleCharacterGetsTheRealTag()
    {
        var handEdited = Tag + (char)0x200B;

        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, tags: [handEdited]), principals: Principals(), arguments: $"-ClientId '{AppId}'");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        AssertStrings([handEdited, Tag], run.Single("PATCH", $"/applications/{ObjectId}").GetProperty("tags"));
    }

    [TestMethod]
    public async Task ASignInPermissionWhoseTypeDiffersOnlyByAnInvisibleCharacterIsDeclaredAgain()
    {
        object[] access =
        [
            new
            {
                resourceAppId = GraphAppId,
                resourceAccess = new object[] { new { id = OpenIdScopeId, type = "Scope" + (char)0x00AD }, new { id = ProfileScopeId, type = "Scope" } },
            },
        ];

        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, requiredResourceAccess: access), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        var graph = run.Single("PATCH", $"/applications/{ObjectId}").GetProperty("requiredResourceAccess").EnumerateArray().Single();
        CollectionAssert.Contains(
            graph.GetProperty("resourceAccess").EnumerateArray().Select(item => $"{item.GetProperty("id").GetString()}={item.GetProperty("type").GetString()}").ToArray(),
            $"{OpenIdScopeId}=Scope");
    }

    [TestMethod]
    public async Task ARegistrationWhoseNameDiffersOnlyByAnInvisibleCharacterStopsTheScriptInsteadOfASecondOne()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, displayName: "DevopsApp-local" + (char)0x200B), principals: Principals());

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, "A second registration was created next to one whose name only looks different.");
        Assert.Contains("looks like 'DevopsApp-local' but differs by an invisible character", run.Output);
        Assert.Contains($"'DevopsApp-local{Escaped(0x200B)}', client ID {AppId}", run.Output);
        Assert.Contains($"-ClientId {AppId}", run.Output);
    }

    [TestMethod]
    public async Task ARegistrationNamedByClientIdShowsAnInvisibleCharacterInItsNameEscaped()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, displayName: "DevopsApp-local" + (char)0x200B), principals: Principals(), arguments: $"-ClientId '{AppId}'");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.Contains($"'DevopsApp-local{Escaped(0x200B)}', client ID {AppId}", run.Output);
    }

    [TestMethod]
    [DataRow(0x212A)]
    [DataRow(0x0130)]
    public async Task ADisplayNameWithANonAsciiLetterThatMatchesAnAsciiOneIgnoringCaseIsRefusedBeforeAzRuns(int letter)
    {
        var run = await RunAsync(apps: "[]", principals: "[]", arguments: $"-DisplayName 'DevopsApp-{(char)letter}'");

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.AzCalls, run.Output);
    }

    [TestMethod]
    [DataRow(0x00AD)]
    [DataRow(0x200B)]
    [DataRow(0xFEFF)]
    public async Task ARedirectBaseUrlWithAnInvisibleCharacterIsRefusedBeforeAzRuns(int invisible)
    {
        var run = await RunAsync(apps: "[]", principals: "[]", arguments: $"-DisplayName 'DevopsApp-hosted' -RedirectBaseUrl 'https://app{(char)invisible}.example.com'");

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.AzCalls, run.Output);
        Assert.Contains($"https://app{Escaped(invisible)}.example.com", run.Output);
    }

    [TestMethod]
    public async Task ALogoutUrlWithAnInvisibleCharacterIsRefusedBeforeAzRuns()
    {
        var run = await RunAsync(apps: "[]", principals: "[]", arguments: $"-LogoutUrl '{LogoutUrl}{(char)0x200B}'");

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.AzCalls, run.Output);
        Assert.Contains($"{LogoutUrl}{Escaped(0x200B)}", run.Output);
    }

    // U+FE0F is a nonspacing mark, not a format character, so the URL is accepted; the invariant culture ignores it.
    [TestMethod]
    public async Task TwoRedirectBaseUrlsThatDifferOnlyByAVariationSelectorEachGetTheirRedirectUris()
    {
        var other = $"https://app{(char)0xFE0F}.example.com";

        var run = await RunAsync(apps: "[]", principals: "[]", arguments: $"-DisplayName 'DevopsApp-hosted' -RedirectBaseUrl https://app.example.com, '{other}'");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        AssertStrings([.. HostedRedirectUris, $"{other}/signin-oidc", $"{other}/signout-callback-oidc"], run.Single("POST", "/applications").GetProperty("web").GetProperty("redirectUris"));
    }

    [TestMethod]
    public async Task TheTextCompareTellsNullFromEmpty()
    {
        var run = await RunFunctionsAsync("@((Test-SameText $null ''), (Test-SameText '' $null), (Test-SameText $null $null), (Test-SameText 'a' 'a')) -join ','");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.AreEqual("False,False,True,True", run.Output.Trim());
    }

    [TestMethod]
    [DataRow("1")]
    [DataRow("([guid]::Empty)")]
    [DataRow("@('a')")]
    public async Task TheTextCompareRefusesAValueThatIsNotText(string value)
    {
        var run = await RunFunctionsAsync($"Test-SameText {value} 'a'");

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
    }

    [TestMethod]
    public async Task FormatTextEscapesEveryCharacterOutsidePrintableAscii()
    {
        var run = await RunFunctionsAsync("Format-Text \"a$([char]0x00AD)b$([char]0x200B)$([char]0x0301)$([char]0x00F1)$([char]0x0009)$([char]0x0000)~ \"");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.AreEqual($"a{Escaped(0x00AD)}b{Escaped(0x200B)}{Escaped(0x0301)}{Escaped(0x00F1)}{Escaped(0x0009)}{Escaped(0x0000)}~ ", run.Output.TrimEnd('\r', '\n'));
    }

    [TestMethod]
    public async Task ARegistrationWhoseNameDiffersOnlyInCaseIsStillTheOneNamed()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris, displayName: "devopsapp-LOCAL"), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, run.Output);
        Assert.Contains("No changes.", run.Output);
    }

    [TestMethod]
    public async Task AServicePrincipalTagThatDiffersOnlyByAnInvisibleCharacterIsNoted()
    {
        var run = await RunAsync(apps: App(AllRoles(), LocalRedirectUris), principals: Principals(tags: [IntegratedAppTag[0] + (char)0x200B]));

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.Contains("default filter hides this service principal", run.Output);
    }

    private static void AssertTheFiveRoles(JsonElement roles)
    {
        Assert.AreEqual(JsonValueKind.Array, roles.ValueKind, $"appRoles must be a JSON array, not {roles.ValueKind}: {roles.GetRawText()[..Math.Min(200, roles.GetRawText().Length)]}");
        var expected = ScriptRoles().Select(role => $"{role.GetProperty("value").GetString()}={role.GetProperty("id").GetString()}").ToArray();
        var sent = roles.EnumerateArray().ToArray();
        Assert.IsTrue(sent.All(role => role.ValueKind == JsonValueKind.Object), roles.GetRawText());
        CollectionAssert.AreEquivalent(expected, sent.Select(role => $"{role.GetProperty("value").GetString()}={role.GetProperty("id").GetString()}").ToArray());
        Assert.IsTrue(sent.All(role => role.GetProperty("isEnabled").GetBoolean()), roles.GetRawText());
        Assert.IsTrue(sent.All(role => role.GetProperty("allowedMemberTypes").ValueKind == JsonValueKind.Array && role.GetProperty("allowedMemberTypes").EnumerateArray().Select(type => type.GetString()).SequenceEqual(UserOnly)), roles.GetRawText());
    }

    private static void AssertSignInScopesOnly(JsonElement access)
    {
        Assert.AreEqual(JsonValueKind.Array, access.ValueKind, access.GetRawText());
        var resource = access.EnumerateArray().Single();
        Assert.AreEqual(GraphAppId, resource.GetProperty("resourceAppId").GetString(), access.GetRawText());
        CollectionAssert.AreEquivalent(
            new[] { $"{OpenIdScopeId}=Scope", $"{ProfileScopeId}=Scope" },
            resource.GetProperty("resourceAccess").EnumerateArray().Select(item => $"{item.GetProperty("id").GetString()}={item.GetProperty("type").GetString()}").ToArray(),
            "Sign-in asks for openid and profile only; Program.cs removes offline_access.");
    }

    private static void AssertStrings(string[] expected, JsonElement array)
    {
        Assert.AreEqual(JsonValueKind.Array, array.ValueKind, array.GetRawText());
        CollectionAssert.AreEquivalent(expected, array.EnumerateArray().Select(item => item.GetString()).ToArray());
    }

    private static JsonElement[] ScriptRoles()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(UiSources.RepositoryRoot(), "tools", "setup", "app-roles.json")));
        return [.. json.RootElement.EnumerateArray().Select(role => role.Clone())];
    }

    private static object[] AllRoles(string? changed = null, string? appendTo = null, char appended = default) =>
        [.. ScriptRoles().Select(role => role.GetProperty("value").GetString() == "Admin" ? Role(role, changed, appendTo, appended) : Role(role))];

    private static object Role(JsonElement role, string? changed = null, string? appendTo = null, char appended = default)
    {
        string Text(string field) => role.GetProperty(field).GetString() + (appendTo == field ? appended.ToString() : string.Empty);

        return new
        {
            id = role.GetProperty("id").GetString(),
            value = changed == "value" ? "PlatformAdmin" : Text("value"),
            displayName = Text("displayName"),
            description = Text("description"),
            allowedMemberTypes = changed == "allowedMemberTypes" ? ["User", "Application"] : appendTo == "allowedMemberTypes" ? ["User" + appended] : UserOnly,
            isEnabled = changed != "isEnabled",
            origin = "Application",
        };
    }

    private static object HandMadeRole(string id, string value) =>
        new { id, value, displayName = "Made by hand", description = "Made by hand.", allowedMemberTypes = UserOnly, isEnabled = true, origin = "Application" };

    private static object[] SignInScopes() =>
    [
        new
        {
            resourceAppId = GraphAppId,
            resourceAccess = new object[] { new { id = OpenIdScopeId, type = "Scope" }, new { id = ProfileScopeId, type = "Scope" } },
        },
    ];

    private static string App(object[] roles, string[] redirectUris, string[]? tags = null, string? logoutUrl = LogoutUrl, object[]? requiredResourceAccess = null, string displayName = "DevopsApp-local") => JsonSerializer.Serialize(new[]
    {
        new
        {
            id = ObjectId,
            appId = AppId,
            displayName,
            signInAudience = "AzureADMyOrg",
            tags = tags ?? [Tag],
            appRoles = roles,
            requiredResourceAccess = requiredResourceAccess ?? SignInScopes(),
            web = new
            {
                homePageUrl = (string?)null,
                logoutUrl,
                redirectUris,
                implicitGrantSettings = new { enableIdTokenIssuance = false, enableAccessTokenIssuance = false },
            },
        },
    });

    private static string Principals(bool assignmentRequired = true, string[]? tags = null) =>
        JsonSerializer.Serialize(new[] { new { id = PrincipalId, tags = tags ?? IntegratedAppTag, appRoleAssignmentRequired = assignmentRequired } });

    private static async Task<ScriptRun> RunAsync(string apps, string principals, string arguments = "", bool confirm = true)
    {
        var folder = Directory.CreateTempSubdirectory("devopsapp-setup-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "apps.json"), apps);
            File.WriteAllText(Path.Combine(folder.FullName, "principals.json"), principals);
            var harness = Path.Combine(folder.FullName, "harness.ps1");
            File.WriteAllText(harness, Harness(ScriptPath(), folder.FullName, confirm ? $"{arguments} -Confirm:$false" : arguments));

            var (exitCode, output) = await RunPwshAsync(harness);

            var rest = Directory.EnumerateFiles(folder.FullName, "rest-*.txt")
                .Order(StringComparer.Ordinal)
                .Select(file =>
                {
                    var call = File.ReadAllText(file).Trim().Split(' ', 2);
                    using var body = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(file, ".json")));
                    return new RestCall(call[0], call[1], body.RootElement.Clone());
                })
                .ToList();
            var calls = Path.Combine(folder.FullName, "calls.txt");
            var azCalls = File.Exists(calls) ? File.ReadAllLines(calls) : [];
            return new ScriptRun(exitCode, output, rest, azCalls);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // Defines the script's functions without running its body, so they are called with no az at all.
    private static async Task<(int ExitCode, string Output)> RunFunctionsAsync(string expression)
    {
        var folder = Directory.CreateTempSubdirectory("devopsapp-setup-");
        try
        {
            var harness = Path.Combine(folder.FullName, "functions.ps1");
            File.WriteAllText(harness, $$"""
                Set-StrictMode -Version Latest
                $ErrorActionPreference = 'Stop'
                $tokens = $null
                $errors = $null
                $ast = [System.Management.Automation.Language.Parser]::ParseFile('{{ScriptPath().Replace("'", "''", StringComparison.Ordinal)}}', [ref] $tokens, [ref] $errors)
                foreach ($function in $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
                    . ([scriptblock]::Create($function.Extent.Text))
                }

                {{Guarded(expression)}}
                """);

            return await RunPwshAsync(harness);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static async Task<(int ExitCode, string Output)> RunPwshAsync(string harness)
    {
        var start = new ProcessStartInfo("pwsh") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])["-NoProfile", "-NonInteractive", "-File", harness])
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("pwsh did not start.");
        using var timeout = new CancellationTokenSource(RunTimeout);
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await output + await error);
    }

    private static string ScriptPath() => Path.Combine(UiSources.RepositoryRoot(), "tools", "setup", "Set-AppRegistration.ps1");

    private static string Escaped(int codePoint) => @"\u{" + codePoint.ToString("X4", CultureInfo.InvariantCulture) + "}";

    private static string Harness(string script, string folder, string arguments) => $$"""
        $ErrorActionPreference = 'Stop'
        $global:StubFolder = '{{folder.Replace("'", "''", StringComparison.Ordinal)}}'
        $global:StubRest = 0
        function global:az {
            $a = @($args)
            $global:LASTEXITCODE = 0
            $line = $a -join ' '
            Add-Content -LiteralPath (Join-Path $global:StubFolder 'calls.txt') -Value $line
            if ($line -like 'account show*') { return '{{TenantId}}' }
            if ($line -like 'ad app list*') { return Get-Content -LiteralPath (Join-Path $global:StubFolder 'apps.json') -Raw }
            if ($line -like 'ad sp list*') { return Get-Content -LiteralPath (Join-Path $global:StubFolder 'principals.json') -Raw }
            if ($line -like 'rest *') {
                $global:StubRest++
                $method = $a[[array]::IndexOf($a, '--method') + 1]
                $uri = $a[[array]::IndexOf($a, '--uri') + 1]
                $body = ([string] $a[[array]::IndexOf($a, '--body') + 1]).Substring(1)
                $name = Join-Path $global:StubFolder ('rest-{0:D2}' -f $global:StubRest)
                Copy-Item -LiteralPath $body -Destination "$name.json"
                Set-Content -LiteralPath "$name.txt" -Value "$method $uri"
                if ($uri -like '*/servicePrincipals') { return '{"id":"{{PrincipalId}}"}' }
                if ($method -eq 'POST') { return '{"id":"{{ObjectId}}","appId":"{{AppId}}","displayName":"DevopsApp-local"}' }
                return ''
            }

            $global:LASTEXITCODE = 1
        }

        {{Guarded($"& '{script.Replace("'", "''", StringComparison.Ordinal)}' -TenantId '{TenantId}' {arguments}")}}
        """;

    // pwsh writes an uncaught error with colour codes, wrapped at the console width, which differs between machines;
    // the message alone, on one line, reads the same everywhere.
    private static string Guarded(string body) => $$"""
        $PSStyle.OutputRendering = 'PlainText'
        try {
            {{body}}
        }
        catch {
            [Console]::Error.WriteLine($_.Exception.Message)
            [Console]::Error.WriteLine($_.ScriptStackTrace)
            exit 1
        }
        """;

    private sealed record RestCall(string Method, string Uri, JsonElement Body);

    private sealed record ScriptRun(int ExitCode, string Output, IReadOnlyList<RestCall> Rest, IReadOnlyList<string> AzCalls)
    {
        public JsonElement Single(string method, string path, Func<JsonElement, bool>? which = null)
        {
            var calls = Rest.Where(call => call.Method == method && call.Uri.EndsWith(path, StringComparison.Ordinal) && (which is null || which(call.Body))).ToList();
            Assert.HasCount(1, calls, $"Expected one {method} {path}; the run was:\n{Output}");
            return calls[0].Body;
        }
    }
}
