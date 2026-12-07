using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>
/// V5 (docs/16): what-if with <c>ProviderNoRbac</c>. Run once with the developer's session and once with the
/// preview test identity (DEVOPSAPP_TEST_CLIENT_ID + DEVOPSAPP_TEST_CERT_THUMBPRINT) to prove the smallest role.
/// Nothing is created: what-if only predicts.
/// </summary>
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
public sealed class PreviewLiveTests
{
    private const string AccountName = "stdevopsappprobe";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task PredictsACreateWithoutCreatingAnything()
    {
        LiveAzure.RequireEnabled();
        await using var services = LiveAzure.BuildServices();
        var preview = services.GetRequiredService<IPreviewService>();
        var blueprint = BlueprintRegistry.StoragePrivate;
        var deployment = PreparedDeployment.Prepare(
            new TemplateGate(new SecretScanner(CanarySet.None, TimeProvider.System)),
            new DeploymentInputs(blueprint.Key, blueprint.Version, "probe", 1, "dev", LiveAzure.Scope, 1, new Dictionary<string, string?>
            {
                ["accountName"] = AccountName,
                ["sku"] = "Standard_LRS",
            }));

        var result = await preview.PreviewAsync(deployment, TestContext.CancellationToken);

        foreach (var change in result.Changes)
        {
            TestContext.WriteLine($"{change.Kind}: {change.ResourceId[(change.ResourceId.LastIndexOf('/') + 1)..]}");
        }

        Assert.IsTrue(result.Changes.Any(c => c.Kind == PredictedChangeKind.Create
            && c.ResourceId.EndsWith($"/storageAccounts/{AccountName}", StringComparison.OrdinalIgnoreCase)));
    }
}
