using Decasoft.DevOpsPlatform.Application.Azure.Previews;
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
    // A user-assigned identity: free, and enough to see a predicted Create.
    private const string Template = """
        {
          "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
          "contentVersion": "1.0.0.0",
          "parameters": { "identityName": { "type": "string" } },
          "resources": [
            {
              "type": "Microsoft.ManagedIdentity/userAssignedIdentities",
              "apiVersion": "2023-01-31",
              "name": "[parameters('identityName')]",
              "location": "[resourceGroup().location]"
            }
          ]
        }
        """;

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task PredictsACreateWithoutCreatingAnything()
    {
        LiveAzure.RequireEnabled();
        await using var services = LiveAzure.BuildServices();
        var preview = services.GetRequiredService<IPreviewService>();

        var result = await preview.PreviewAsync(
            LiveAzure.Scope,
            Template,
            """{ "identityName": { "value": "id-devopsapp-preview-probe" } }""",
            TestContext.CancellationToken);

        foreach (var change in result.Changes)
        {
            TestContext.WriteLine($"{change.Kind}: {change.ResourceId[(change.ResourceId.LastIndexOf('/') + 1)..]}");
        }

        Assert.IsTrue(result.Changes.Any(c => c.Kind == PredictedChangeKind.Create
            && c.ResourceId.EndsWith("/userAssignedIdentities/id-devopsapp-preview-probe", StringComparison.OrdinalIgnoreCase)));
    }
}
