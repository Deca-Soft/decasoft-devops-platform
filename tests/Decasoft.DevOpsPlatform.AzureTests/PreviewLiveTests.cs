using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>
/// V5 (docs/16): what-if with <c>ProviderNoRbac</c> under the preview service principal alone (DOP-99): the inventory's
/// credential is left unset, so a call that used it would fail. Needs DEVOPSAPP_PREVIEW_CLIENT_ID and
/// DEVOPSAPP_PREVIEW_CERT_THUMBPRINT (its certificate in <c>CurrentUser\My</c>, Windows only) besides the tenant, subscription and
/// test group. Nothing is created: what-if only predicts.
/// </summary>
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
[OSCondition(OperatingSystems.Windows)]
public sealed class PreviewLiveTests
{
    private const string AccountName = "stdevopsappprobe";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ThePreviewIdentityPredictsACreateWithoutCreatingAnything()
    {
        LiveAzure.RequireEnabled();
        await using var services = PreviewServices();
        var preview = services.GetRequiredService<IPreviewService>();

        var result = await preview.PreviewAsync(Prepare(LiveAzure.Scope), TestContext.CancellationToken);

        foreach (var change in result.Changes)
        {
            TestContext.WriteLine($"{change.Kind}: {change.ResourceId[(change.ResourceId.LastIndexOf('/') + 1)..]}");
        }

        Assert.IsTrue(result.Changes.Any(c => c.Kind == PredictedChangeKind.Create
            && c.ResourceId.EndsWith($"/storageAccounts/{AccountName}", StringComparison.OrdinalIgnoreCase)));
    }

    // The preview role is assigned on the test group only, so a group beside it is refused: Azure's code, never its message.
    [TestMethod]
    public async Task ARefusalOutsideThePreviewRolesScopeKeepsOnlyAzuresCode()
    {
        LiveAzure.RequireEnabled();
        await using var services = PreviewServices();
        var preview = services.GetRequiredService<IPreviewService>();
        var outside = ResourceGroupScope.Create(LiveAzure.Scope.SubscriptionId, "rg-devopsapp-dop99-not-there");

        var error = await Assert.ThrowsExactlyAsync<PreviewFailedException>(() => preview.PreviewAsync(Prepare(outside), TestContext.CancellationToken));

        TestContext.WriteLine($"{error.FailureCode} {error.AzureErrorCode}");
        Assert.AreEqual(PreviewFailureCodes.AzureError, error.FailureCode);
        Assert.IsNotNull(error.AzureErrorCode, "Azure answered with a code.");
        Assert.AreEqual(error.AzureErrorCode, PreviewRun.AzureErrorCodeOrNull(error.AzureErrorCode));
        Assert.IsNull(error.InnerException);
    }

    private static ServiceProvider PreviewServices() => LiveAzure.BuildServicesFrom(new Dictionary<string, string?>
    {
        ["Azure:Credential"] = "None",
        ["Azure:Preview:Credential"] = "CertificateFromUserStore",
        ["Azure:Preview:TenantId"] = LiveAzure.Required("DEVOPSAPP_TEST_TENANT_ID"),
        ["Azure:Preview:ClientId"] = LiveAzure.Required("DEVOPSAPP_PREVIEW_CLIENT_ID"),
        ["Azure:Preview:CertificateThumbprint"] = LiveAzure.Required("DEVOPSAPP_PREVIEW_CERT_THUMBPRINT"),
    });

    private static PreparedDeployment Prepare(ResourceGroupScope scope)
    {
        var blueprint = BlueprintRegistry.StoragePrivate;
        return PreparedDeployment.Prepare(
            new TemplateGate(new SecretScanner(CanarySet.None, TimeProvider.System)),
            new DeploymentInputs(blueprint.Key, blueprint.Version, "probe", 1, "dev", scope, 1, new Dictionary<string, string?>
            {
                ["accountName"] = AccountName,
                ["sku"] = "Standard_LRS",
            }));
    }
}
