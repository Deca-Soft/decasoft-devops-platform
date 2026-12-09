using Decasoft.DevOpsPlatform.Infrastructure.Claude;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Decasoft.DevOpsPlatform.UnitTests.Agents;

/// <summary>The start-up checks of docs/23 §8.1 and §8.2, as decided on 2026-12-08 (DOP-161 comment 10153).</summary>
[TestClass]
public sealed class ClaudeCredentialTests
{
    private const string Canary = "sk-ant-oat01-dopcanary7Q2Z9X4K8M3W5R1T";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void TheSubscriptionThroughTheLocalSignInIsTheDefault() =>
        Assert.AreEqual(ClaudeCredentialKind.ClaudeCli, new ClaudeCredentialOptions().Kind);

    [TestMethod]
    public void TheLocalSignInPassesOnADevelopersMachine() =>
        Assert.IsTrue(Validate(ClaudeCredentialKind.ClaudeCli, secret: null, Environments.Development).Succeeded);

    [TestMethod]
    [DataRow("Production")]
    [DataRow("Testing")]
    [DataRow("Staging")]
    public void TheLocalSignInIsRefusedOutsideDevelopment(string environment) =>
        AssertRefused(Validate(ClaudeCredentialKind.ClaudeCli, secret: null, environment), "ClaudeCli is only for Development");

    [TestMethod]
    public void TheLocalSignInIsRefusedOnAppService() =>
        AssertRefused(Validate(ClaudeCredentialKind.ClaudeCli, secret: null, Environments.Development, new() { ["WEBSITE_SITE_NAME"] = "devopsapp-agents" }), "refused on App Service");

    [TestMethod]
    public void TheLocalSignInWithASecretIsRefusedWithoutShowingIt() =>
        AssertRefused(Validate(ClaudeCredentialKind.ClaudeCli, Canary, Environments.Development), "ClaudeCli takes no Claude:Credential:Secret");

    [TestMethod]
    public void TheSubscriptionTokenKindWithoutItsTokenIsRefused() =>
        AssertRefused(Validate(ClaudeCredentialKind.ClaudeCliToken, secret: null, Environments.Production, new() { ["WEBSITE_SITE_NAME"] = "devopsapp-agents" }), "ClaudeCliToken needs Claude:Credential:Secret");

    [TestMethod]
    [DataRow("Development", null)]
    [DataRow("Production", "devopsapp-agents")]
    public void TheSubscriptionTokenKindWithItsTokenPassesLocallyAndInTheCloud(string environment, string? siteName)
    {
        var settings = siteName is null ? [] : new Dictionary<string, string?> { ["WEBSITE_SITE_NAME"] = siteName };

        Assert.IsTrue(Validate(ClaudeCredentialKind.ClaudeCliToken, Canary, environment, settings).Succeeded);
    }

    [TestMethod]
    [DataRow("Development")]
    [DataRow("Production")]
    public void TheApiKeyKindIsRefusedUntilTheSpendLimitsExist(string environment) =>
        AssertRefused(Validate(ClaudeCredentialKind.ApiKey, Canary, environment), "until the chat's spend limits exist (DOP-188, DOP-189)");

    [TestMethod]
    [DataRow("ANTHROPIC_API_KEY")]
    [DataRow("ANTHROPIC_AUTH_TOKEN")]
    [DataRow("CLAUDE_CODE_OAUTH_TOKEN")]
    public void AnInheritedCredentialVariableOnAppServiceStopsTheHost(string variable) =>
        AssertRefused(
            Validate(ClaudeCredentialKind.ClaudeCliToken, Canary, Environments.Production, new() { ["WEBSITE_SITE_NAME"] = "devopsapp-agents", [variable] = Canary }),
            $"{variable} is set in this App Service's environment");

    [TestMethod]
    public void ASecretInAnAppSettingsFileStopsTheHost()
    {
        var folder = Directory.CreateTempSubdirectory("dop161-settings-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "appsettings.Development.json"), System.Text.Json.JsonSerializer.Serialize(new { Claude = new { Credential = new { Kind = "ClaudeCliToken", Secret = Canary } } }));
            var configuration = new ConfigurationBuilder().SetBasePath(folder.FullName).AddJsonFile("appsettings.Development.json").Build();

            var result = new ClaudeCredentialOptionsValidator(new FakeHostEnvironment(Environments.Development), configuration)
                .Validate(null, new ClaudeCredentialOptions { Kind = ClaudeCredentialKind.ClaudeCliToken, Secret = Canary });

            AssertRefused(result, "Claude:Credential:Secret is set in an appsettings file");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(
        ClaudeCredentialKind kind, string? secret, string environment, Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build();
        return new ClaudeCredentialOptionsValidator(new FakeHostEnvironment(environment), configuration)
            .Validate(null, new ClaudeCredentialOptions { Kind = kind, Secret = secret });
    }

    private static void AssertRefused(Microsoft.Extensions.Options.ValidateOptionsResult result, string expected)
    {
        Assert.IsTrue(result.Failed, "The host must refuse to start.");
        Assert.Contains(expected, result.FailureMessage);
        Assert.DoesNotContain(Canary, result.FailureMessage, "A start-up check names the setting, never its value.");
    }

    private sealed class FakeHostEnvironment(string environment) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environment;

        public string ApplicationName { get; set; } = "Decasoft.DevOpsPlatform.Hosts.Agents";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
