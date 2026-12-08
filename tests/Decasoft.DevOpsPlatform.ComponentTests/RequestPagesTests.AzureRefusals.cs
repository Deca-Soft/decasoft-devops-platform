using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// Seen live (Sebs, 2026-12-08): a refusal for a missing permission is not fixed by new parameters; an Admin grants the role.
public sealed partial class RequestPagesTests
{
    [TestMethod]
    [DataRow("AuthorizationFailed")]
    [DataRow("LinkedAuthorizationFailed")]
    public void APreviewAzureRefusedForAMissingPermissionAsksAnAdminForTheRoleNotForNewParameters(string azureCode)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(WithPreview(Page(isMine: true, status: ChangeRequestStatus.Draft), Failed(azureCode)));
        using var context = CreateContext();

        var shown = Text(RenderDetail(context), TestIds.RequestPreviewFailed);

        Assert.Contains($"The platform's Azure identity has no access to this resource group ({azureCode}). An Admin must grant it the preview role there.", shown);
        Assert.DoesNotContain("parameters", shown);
    }

    [TestMethod]
    public void APreviewAzureRefusedForTheTemplateStillSuggestsNewParameters()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(WithPreview(Page(isMine: true, status: ChangeRequestStatus.Draft), Failed("InvalidTemplateDeployment")));
        using var context = CreateContext();

        Assert.Contains("Azure refused the preview (InvalidTemplateDeployment). Change the parameters and preview again.", Text(RenderDetail(context), TestIds.RequestPreviewFailed));
    }

    [TestMethod]
    public void AVerificationAzureRefusedForAMissingPermissionAsksAnAdminForTheRole()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Run, mayMarkRun: true) with
        {
            LatestVerification = VerificationOf(VerificationStatus.CouldNotVerify, VerificationFailureCodes.AzureError, "AuthorizationFailed"),
        });
        using var context = CreateContext();

        Assert.Contains(
            "the platform's Azure identity has no access to this resource group (AuthorizationFailed). An Admin must grant it the preview role there.",
            Text(RenderDetail(context), TestIds.RequestVerification));
    }

    private static PreviewRunDto Failed(string azureCode) => new(
        1, RequestId, 1, LatestHash, PreviewRunStatus.Failed, Now, Now.AddMinutes(15), Now, Now.AddMinutes(1), null, null, 0, [], PreviewFailureCodes.AzureError, azureCode);
}
