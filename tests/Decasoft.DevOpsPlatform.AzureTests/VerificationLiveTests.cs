using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>
/// DOP-191: the verification's two reads under the preview service principal, as <see cref="PreviewLiveTests"/> sets it up, on a
/// request nobody ran: its deployment stack is not there, and what-if with full payloads counts the account as a difference.
/// Nothing is created: a stack read and what-if only read and predict.
/// </summary>
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
[OSCondition(OperatingSystems.Windows)]
public sealed class VerificationLiveTests
{
    private const string AccountName = "stdevopsappverify";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AStackThatWasNeverDeployedReadsAsNotFound()
    {
        LiveAzure.RequireEnabled();
        await using var services = PreviewServices();
        var reader = services.GetRequiredService<IRunVerificationReader>();
        var deployment = Prepare();

        var stack = await reader.ReadStackAsync(deployment.Scope, deployment.StackName, TestContext.CancellationToken);

        Assert.IsNull(stack);
    }

    [TestMethod]
    public async Task AnAccountThatWasNeverDeployedComparesAsACreate()
    {
        LiveAzure.RequireEnabled();
        await using var services = PreviewServices();
        var reader = services.GetRequiredService<IRunVerificationReader>();

        var changes = await reader.CompareAsync(Prepare(), TestContext.CancellationToken);

        foreach (var change in changes)
        {
            TestContext.WriteLine($"{change.Kind} ({change.Properties.Count} properties): {change.ResourceId[(change.ResourceId.LastIndexOf('/') + 1)..]}");
        }

        Assert.IsTrue(changes.Any(c => c.Kind == PreviewChangeKind.Create
            && c.ResourceId.EndsWith($"/storageAccounts/{AccountName}", StringComparison.OrdinalIgnoreCase)));
    }

    private static ServiceProvider PreviewServices() => LiveAzure.BuildServicesFrom(new Dictionary<string, string?>
    {
        ["Azure:Credential"] = "None",
        ["Azure:Preview:Credential"] = "CertificateFromUserStore",
        ["Azure:Preview:TenantId"] = LiveAzure.Required("DEVOPSAPP_TEST_TENANT_ID"),
        ["Azure:Preview:ClientId"] = LiveAzure.Required("DEVOPSAPP_PREVIEW_CLIENT_ID"),
        ["Azure:Preview:CertificateThumbprint"] = LiveAzure.Required("DEVOPSAPP_PREVIEW_CERT_THUMBPRINT"),
    });

    private static PreparedDeployment Prepare()
    {
        var blueprint = BlueprintRegistry.StoragePrivate;
        return PreparedDeployment.Prepare(
            new TemplateGate(new SecretScanner(CanarySet.None, TimeProvider.System)),
            new DeploymentInputs(blueprint.Key, blueprint.Version, "probe", 1, "dev", LiveAzure.Scope, 1, new Dictionary<string, string?>
            {
                ["accountName"] = AccountName,
                ["sku"] = "Standard_LRS",
            }));
    }
}
