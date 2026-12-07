using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;
using global::Azure.ResourceManager.Resources.Deployments.Models;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class PreviewContentTests
{
    [TestMethod]
    public void ThePreviewSendsTheGatedTemplateAndExactlyTheValidatedParameters()
    {
        var prepared = DeploymentFixture.Prepare();

        var properties = ArmWhatIfPreviewService.WhatIfProperties(prepared);

        Assert.AreEqual(prepared.TemplateJson, properties.Template.ToString());
        Assert.IsTrue(
            DeploymentFixture.SameJson(
                """
                {
                  "accountName": { "value": "stbilling01" },
                  "sku": { "value": "Standard_LRS" },
                  "projectKey": { "value": "billing" },
                  "environmentName": { "value": "dev" },
                  "requestId": { "value": 42 }
                }
                """,
                properties.Parameters.ToString()),
            properties.Parameters.ToString());
        Assert.AreEqual(ArmDeploymentMode.Incremental, properties.Mode);
        Assert.AreEqual(ValidationLevel.ProviderNoRbac, properties.ValidationLevel);
        Assert.AreEqual(WhatIfResultFormat.ResourceIdOnly, properties.WhatIfResultFormat);
    }

    [TestMethod]
    public void ACallerValueChangedAfterPreparingNeverReachesThePreview()
    {
        var values = DeploymentFixture.Values();
        var prepared = DeploymentFixture.Prepare(values);
        values["accountName"] = "x'; rm -rf / #";

        var properties = ArmWhatIfPreviewService.WhatIfProperties(prepared);

        Assert.DoesNotContain("rm -rf", properties.Parameters.ToString());
        Assert.Contains("stbilling01", properties.Parameters.ToString());
    }
}
