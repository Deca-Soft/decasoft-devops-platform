using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>
/// The first-deploy blueprints (DOP-203 to DOP-205) previewed by the preview identity alone, as <see cref="PreviewLiveTests"/>
/// does for storage-private: each predicts a Create of its own resources in the test group and nothing else, and nothing is
/// created. The App Service one also needs DEVOPSAPP_TEST_WEB_IDENTITY_ID and DEVOPSAPP_TEST_PREVIEW_IDENTITY_ID, the resource
/// IDs of two user-assigned identities the site can name.
/// </summary>
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
[OSCondition(OperatingSystems.Windows)]
public sealed class BlueprintPreviewLiveTests
{
    private const string ProbeAddress = "20.42.1.7";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task TheAppServiceBlueprintPredictsACreateOfThePlanAndTheSiteOnly()
    {
        LiveAzure.RequireEnabled();

        await PredictsOnlyCreatesAsync(
            BlueprintRegistry.AppServicePrivate,
            new Dictionary<string, string?>
            {
                ["appName"] = "devopsapp-dop203-probe",
                ["planName"] = "asp-devopsapp-dop203-probe",
                ["sku"] = "F1",
                ["allowedAddresses"] = ProbeAddress,
                ["webIdentityResourceId"] = LiveAzure.Required("DEVOPSAPP_TEST_WEB_IDENTITY_ID"),
                ["webIdentityClientId"] = Guid.NewGuid().ToString(),
                ["previewIdentityResourceId"] = LiveAzure.Required("DEVOPSAPP_TEST_PREVIEW_IDENTITY_ID"),
                ["previewIdentityClientId"] = Guid.NewGuid().ToString(),
                ["signInClientId"] = Guid.NewGuid().ToString(),
                ["entraServicePrincipalId"] = Guid.NewGuid().ToString(),
                ["sqlServerName"] = "devopsapp-dop204-probe",
                ["sqlDatabaseName"] = "DevopsAppDb",
            },
            "/serverfarms/asp-devopsapp-dop203-probe",
            "/sites/devopsapp-dop203-probe",
            "/sites/devopsapp-dop203-probe/basicPublishingCredentialsPolicies/ftp",
            "/sites/devopsapp-dop203-probe/basicPublishingCredentialsPolicies/scm");
    }

    [TestMethod]
    public async Task TheSqlBlueprintPredictsACreateOfTheServerTheDatabaseAndItsRuleOnly()
    {
        LiveAzure.RequireEnabled();

        await PredictsOnlyCreatesAsync(
            BlueprintRegistry.SqlDatabasePrivate,
            new Dictionary<string, string?>
            {
                ["serverName"] = "devopsapp-dop204-probe",
                ["databaseName"] = "DevopsAppDb",
                ["adminGroupObjectId"] = Guid.NewGuid().ToString(),
                ["adminGroupName"] = "DevopsApp SQL admins",
                ["allowedAddresses"] = ProbeAddress,
            },
            "/servers/devopsapp-dop204-probe",
            "/servers/devopsapp-dop204-probe/databases/DevopsAppDb",
            "/servers/devopsapp-dop204-probe/firewallRules/allow-20-42-1-7");
    }

    [TestMethod]
    public async Task TheKeyVaultBlueprintPredictsACreateOfTheVaultOnly()
    {
        LiveAzure.RequireEnabled();

        await PredictsOnlyCreatesAsync(
            BlueprintRegistry.KeyVaultPrivate,
            new Dictionary<string, string?>
            {
                ["vaultName"] = "kv-devopsapp-dop205",
                ["allowedAddresses"] = ProbeAddress,
            },
            "/vaults/kv-devopsapp-dop205");
    }

    // Resources the group already holds come back as Ignore; anything else must be one of this template's Creates.
    private async Task PredictsOnlyCreatesAsync(Blueprint blueprint, Dictionary<string, string?> values, params string[] expectedSuffixes)
    {
        await using var services = LiveAzure.BuildServicesFrom(new Dictionary<string, string?>
        {
            ["Azure:Credential"] = "None",
            ["Azure:Preview:Credential"] = "CertificateFromUserStore",
            ["Azure:Preview:TenantId"] = LiveAzure.Required("DEVOPSAPP_TEST_TENANT_ID"),
            ["Azure:Preview:ClientId"] = LiveAzure.Required("DEVOPSAPP_PREVIEW_CLIENT_ID"),
            ["Azure:Preview:CertificateThumbprint"] = LiveAzure.Required("DEVOPSAPP_PREVIEW_CERT_THUMBPRINT"),
        });
        var preview = services.GetRequiredService<IPreviewService>();
        var prepared = PreparedDeployment.Prepare(
            new TemplateGate(new SecretScanner(CanarySet.None, TimeProvider.System)),
            new DeploymentInputs(blueprint.Key, blueprint.Version, "probe", 1, "dev", LiveAzure.Scope, 1, values));

        var result = await preview.PreviewAsync(prepared, TestContext.CancellationToken);

        foreach (var change in result.Changes)
        {
            TestContext.WriteLine($"{change.Kind}: {change.ResourceId[(change.ResourceId.LastIndexOf('/') + 1)..]}");
        }

        var changed = result.Changes.Where(change => change.Kind != PredictedChangeKind.Ignore).ToList();
        Assert.IsTrue(changed.All(change => change.Kind == PredictedChangeKind.Create), "Only Creates are expected.");
        CollectionAssert.AreEquivalent(
            expectedSuffixes.Select(suffix => suffix.ToUpperInvariant()).ToList(),
            changed.Select(change => expectedSuffixes.FirstOrDefault(suffix => change.ResourceId.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))?.ToUpperInvariant() ?? change.ResourceId).ToList());
    }
}
