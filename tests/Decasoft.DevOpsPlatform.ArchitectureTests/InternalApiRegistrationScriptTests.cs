using System.Diagnostics;
using System.Text.Json;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// Runs tools/setup/Set-InternalApiRegistration.ps1 in pwsh with Azure CLI replaced by a stub, as SetupScriptBodyTests does
/// for the sign-in registration, and reads the Graph bodies it would send. Nothing reaches Azure.
/// </summary>
[TestClass]
public sealed class InternalApiRegistrationScriptTests
{
    private const string TenantId = "11111111-2222-3333-4444-555555555555";
    private const string ObjectId = "66666666-7777-8888-9999-000000000000";
    private const string AppId = "77777777-8888-9999-0000-111111111111";
    private const string PrincipalId = "88888888-9999-0000-1111-222222222222";
    private const string AzureCliAppId = "04b07795-8ddb-461a-bbee-02f9e1bf7b46";
    private const string Tag = "DevopsApp";
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(2);
    private static readonly string[] LocalRedirect = ["https://localhost/signin-oidc"];

    [TestMethod]
    public async Task TheHostedRegistrationIsAnAppOnlyV2ApiWithNoScopeAndNoPreAuthorizedClient()
    {
        var run = await RunAsync("Hosted", apps: "[]", principals: "[]");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        var app = run.Single("POST", "/applications");
        Assert.AreEqual("AzureADMyOrg", app.GetProperty("signInAudience").GetString());
        Assert.AreEqual(2, app.GetProperty("api").GetProperty("requestedAccessTokenVersion").GetInt32());
        var role = app.GetProperty("appRoles").EnumerateArray().Single();
        Assert.AreEqual("Agents.CatalogCaller", role.GetProperty("value").GetString());
        AssertStrings(["Application"], role.GetProperty("allowedMemberTypes"));
        Assert.AreEqual("idtyp", app.GetProperty("optionalClaims").GetProperty("accessToken").EnumerateArray().Single().GetProperty("name").GetString());
        AssertStrings(["api://" + AppId], run.Single("PATCH", $"/applications/{ObjectId}", body => body.TryGetProperty("identifierUris", out _)).GetProperty("identifierUris"));
        foreach (var call in run.Rest)
        {
            Assert.AreEqual(0, CountOf(call.Body, "preAuthorizedApplications"), $"{call.Method} {call.Uri}");
            Assert.AreEqual(0, CountOf(call.Body, "oauth2PermissionScopes"), $"{call.Method} {call.Uri}");
            Assert.IsFalse(call.Body.TryGetProperty("web", out _), $"{call.Method} {call.Uri}: no redirect URI");
        }
    }

    [TestMethod]
    public async Task TheDevelopmentRegistrationIsAV2ApiWithOneAdminScopePreAuthorizedForAzureCliAlone()
    {
        var run = await RunAsync("Development", apps: "[]", principals: "[]");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        var app = run.Single("POST", "/applications");
        Assert.AreEqual("AzureADMyOrg", app.GetProperty("signInAudience").GetString());
        Assert.AreEqual(2, app.GetProperty("api").GetProperty("requestedAccessTokenVersion").GetInt32());
        Assert.AreEqual(0, app.GetProperty("appRoles").GetArrayLength());
        var scope = app.GetProperty("api").GetProperty("oauth2PermissionScopes").EnumerateArray().Single();
        Assert.AreEqual("Agents.DevCaller", scope.GetProperty("value").GetString());
        Assert.AreEqual("Admin", scope.GetProperty("type").GetString());
        AssertStrings(["api://" + AppId], run.Single("PATCH", $"/applications/{ObjectId}", body => body.TryGetProperty("identifierUris", out _)).GetProperty("identifierUris"));
        var api = run.Single("PATCH", $"/applications/{ObjectId}", body => body.TryGetProperty("api", out _)).GetProperty("api");
        var client = api.GetProperty("preAuthorizedApplications").EnumerateArray().Single();
        Assert.AreEqual(AzureCliAppId, client.GetProperty("appId").GetString());
        AssertStrings([scope.GetProperty("id").GetString()!], client.GetProperty("delegatedPermissionIds"));
    }

    [TestMethod]
    [DataRow("Hosted")]
    [DataRow("Development")]
    public async Task EachNewRegistrationIsTaggedAndItsServicePrincipalRequiresAssignment(string kind)
    {
        var run = await RunAsync(kind, apps: "[]", principals: "[]");

        Assert.AreEqual(0, run.ExitCode, run.Output);
        AssertStrings([Tag], run.Single("POST", "/applications").GetProperty("tags"));
        var principal = run.Single("POST", "/servicePrincipals");
        Assert.AreEqual(AppId, principal.GetProperty("appId").GetString());
        Assert.IsTrue(principal.GetProperty("appRoleAssignmentRequired").GetBoolean(), "Without it, Entra issues a token to any principal in the tenant.");
    }

    [TestMethod]
    [DataRow("Hosted")]
    [DataRow("Development")]
    public async Task ARegistrationAsCreatedIsLeftAloneAndReportsNoChanges(string kind)
    {
        var run = await RunAsync(kind, apps: AsCreated(kind), principals: Principals());

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, run.Output);
        Assert.Contains("No changes.", run.Output);
    }

    [TestMethod]
    [DataRow("Hosted", "a pre-authorized client")]
    [DataRow("Hosted", "a delegated scope")]
    [DataRow("Hosted", "the role for users too")]
    [DataRow("Hosted", "a redirect URI")]
    [DataRow("Hosted", "another app ID URI")]
    [DataRow("Development", "another pre-authorized client")]
    [DataRow("Development", "an app role")]
    [DataRow("Development", "the scope for users to consent")]
    public async Task AnythingThatWidensWhoGetsATokenStopsTheScriptBeforeAnyChange(string kind, string widened)
    {
        var run = await RunAsync(kind, apps: AsCreated(kind, widened), principals: Principals());

        Assert.AreNotEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, run.Output);
        Assert.Contains("Conflict:", run.Output);
    }

    [TestMethod]
    public async Task AnExistingServicePrincipalIsMadeToRequireAssignment()
    {
        var run = await RunAsync("Hosted", apps: AsCreated("Hosted"), principals: Principals(assignmentRequired: false));

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.IsTrue(run.Single("PATCH", $"/servicePrincipals/{PrincipalId}").GetProperty("appRoleAssignmentRequired").GetBoolean());
    }

    [TestMethod]
    public async Task WhatIfChangesNothing()
    {
        var run = await RunAsync("Hosted", apps: "[]", principals: "[]", arguments: "-WhatIf", confirm: false);

        Assert.AreEqual(0, run.ExitCode, run.Output);
        Assert.IsEmpty(run.Rest, run.Output);
        Assert.Contains("Nothing was changed.", run.Output);
    }

    [TestMethod]
    public void TheScriptNeverTouchesASecretOrACertificate()
    {
        var script = File.ReadAllText(ScriptPath());

        foreach (var forbidden in (string[])["passwordCredentials", "keyCredentials", "addPassword", "addKey", "credential reset", "clientSecret", "secretText"])
        {
            Assert.DoesNotContain(forbidden, script, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static int CountOf(JsonElement body, string property)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        var count = 0;
        foreach (var member in body.EnumerateObject())
        {
            count += member.Name == property && member.Value.ValueKind == JsonValueKind.Array ? member.Value.GetArrayLength() : CountOf(member.Value, property);
        }

        return count;
    }

    private static void AssertStrings(string[] expected, JsonElement array)
    {
        Assert.AreEqual(JsonValueKind.Array, array.ValueKind);
        CollectionAssert.AreEqual(expected, array.EnumerateArray().Select(item => item.GetString()).ToArray());
    }

    // The registration as the script creates it, read back the way Graph returns it, with one thing changed by hand.
    private static string AsCreated(string kind, string? widened = null)
    {
        var hosted = kind == "Hosted";
        var role = new Dictionary<string, object?>
        {
            ["allowedMemberTypes"] = widened == "the role for users too" ? new[] { "Application", "User" } : new[] { "Application" },
            ["description"] = "The Agents host calls the Internal Agent API of the Web host.",
            ["displayName"] = "Agents catalog caller",
            ["id"] = "5d0f8a62-2c4e-4b7a-9f13-6e8d2a7c4b91",
            ["isEnabled"] = true,
            ["value"] = "Agents.CatalogCaller",
        };
        var scope = new Dictionary<string, object?>
        {
            ["adminConsentDescription"] = "A developer's Agents host calls the Internal Agent API of their own Web host, in Development only.",
            ["adminConsentDisplayName"] = "Call the Internal Agent API as a developer",
            ["id"] = "8a3e6c15-7d2b-4f90-b4a8-1c5e9d7f2a63",
            ["isEnabled"] = true,
            ["type"] = widened == "the scope for users to consent" ? "User" : "Admin",
            ["value"] = "Agents.DevCaller",
        };
        var otherScope = new Dictionary<string, object?> { ["id"] = "1b2c3d4e-5f60-4718-92a3-b4c5d6e7f809", ["isEnabled"] = true, ["type"] = "User", ["value"] = "user_impersonation" };
        var otherRole = new Dictionary<string, object?> { ["allowedMemberTypes"] = new[] { "Application" }, ["id"] = "2c3d4e5f-6071-4829-a3b4-c5d6e7f8091a", ["isEnabled"] = true, ["value"] = "Other" };
        object[] roles = hosted ? [role] : widened == "an app role" ? [otherRole] : [];
        object[] scopes = hosted ? (widened == "a delegated scope" ? [otherScope] : []) : [scope];
        object[] preAuthorized = (hosted, widened) switch
        {
            (true, "a pre-authorized client") => [new { appId = AzureCliAppId, delegatedPermissionIds = new[] { "8a3e6c15-7d2b-4f90-b4a8-1c5e9d7f2a63" } }],
            (true, _) => [],
            (false, "another pre-authorized client") => [new { appId = AzureCliAppId, delegatedPermissionIds = new[] { "8a3e6c15-7d2b-4f90-b4a8-1c5e9d7f2a63" } }, new { appId = "1950a258-227b-4e31-a9cf-717495945fc2", delegatedPermissionIds = new[] { "8a3e6c15-7d2b-4f90-b4a8-1c5e9d7f2a63" } }],
            _ => [new { appId = AzureCliAppId, delegatedPermissionIds = new[] { "8a3e6c15-7d2b-4f90-b4a8-1c5e9d7f2a63" } }],
        };
        return JsonSerializer.Serialize(new[]
        {
            new
            {
                id = ObjectId,
                appId = AppId,
                displayName = hosted ? "DevopsApp Internal Agent API" : "DevopsApp Internal Agent API - Development",
                signInAudience = "AzureADMyOrg",
                tags = new[] { Tag },
                identifierUris = widened == "another app ID URI" ? new[] { "api://" + AppId, "api://devopsapp" } : new[] { "api://" + AppId },
                appRoles = roles,
                api = new { requestedAccessTokenVersion = 2, oauth2PermissionScopes = scopes, preAuthorizedApplications = preAuthorized },
                optionalClaims = hosted ? new { accessToken = new object[] { new { name = "idtyp", essential = false, source = (string?)null } } } : null,
                web = new { redirectUris = widened == "a redirect URI" ? LocalRedirect : Array.Empty<string>() },
            },
        });
    }

    private static string Principals(bool assignmentRequired = true) =>
        JsonSerializer.Serialize(new[] { new { id = PrincipalId, appRoleAssignmentRequired = assignmentRequired } });

    private static async Task<ScriptRun> RunAsync(string kind, string apps, string principals, string arguments = "", bool confirm = true)
    {
        var folder = Directory.CreateTempSubdirectory("devopsapp-setup-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "apps.json"), apps);
            File.WriteAllText(Path.Combine(folder.FullName, "principals.json"), principals);
            var harness = Path.Combine(folder.FullName, "harness.ps1");
            File.WriteAllText(harness, Harness(folder.FullName, $"-Kind {kind} {arguments}" + (confirm ? " -Confirm:$false" : string.Empty)));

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
            return new ScriptRun(exitCode, output, rest);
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

    private static string ScriptPath() => Path.Combine(UiSources.RepositoryRoot(), "tools", "setup", "Set-InternalApiRegistration.ps1");

    private static string Harness(string folder, string arguments) => $$"""
        $ErrorActionPreference = 'Stop'
        $PSStyle.OutputRendering = 'PlainText'
        $global:StubFolder = '{{folder.Replace("'", "''", StringComparison.Ordinal)}}'
        $global:StubRest = 0
        function global:az {
            $a = @($args)
            $global:LASTEXITCODE = 0
            $line = $a -join ' '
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
                if ($method -eq 'POST') { return '{"id":"{{ObjectId}}","appId":"{{AppId}}"}' }
                return ''
            }

            $global:LASTEXITCODE = 1
        }

        try {
            & '{{ScriptPath().Replace("'", "''", StringComparison.Ordinal)}}' -TenantId '{{TenantId}}' {{arguments}}
        }
        catch {
            [Console]::Error.WriteLine($_.Exception.Message)
            exit 1
        }
        """;

    private sealed record RestCall(string Method, string Uri, JsonElement Body);

    private sealed record ScriptRun(int ExitCode, string Output, IReadOnlyList<RestCall> Rest)
    {
        public JsonElement Single(string method, string path, Func<JsonElement, bool>? which = null)
        {
            var calls = Rest.Where(call => call.Method == method && call.Uri.EndsWith(path, StringComparison.Ordinal) && (which is null || which(call.Body))).ToList();
            Assert.HasCount(1, calls, $"Expected one {method} {path}; the run was:\n{Output}");
            return calls[0].Body;
        }
    }
}
