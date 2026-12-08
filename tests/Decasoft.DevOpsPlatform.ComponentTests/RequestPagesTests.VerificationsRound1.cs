using Bunit;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// Round 1 (DOP-191): the run panel says only what is true, for the reader it shows.
public sealed partial class RequestPagesTests
{
    [TestMethod]
    public void VerifyAgainWhileACheckIsAlreadyOpenSaysSoAndNotThatOneWasQueued()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Failed, mayMarkRun: true) with
        {
            LatestVerification = VerificationOf(VerificationStatus.Differences),
        });
        Runner.Answer<ChangeRequestRuns, bool>(false);
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find(VerifyAgain).Click();
        WaitForTheDispatcher(page);

        page.WaitForAssertion(() => Assert.AreEqual("A check is already running.", page.Find($"[data-testid={TestIds.RequestNotice}]").TextContent.Trim()));
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Run, true)]
    [DataRow(ChangeRequestStatus.Failed, false)]
    public void NothingWasMarkedFailedIsSaidOnlyOfARequestInRun(ChangeRequestStatus status, bool said)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: status, mayMarkRun: true) with
        {
            LatestVerification = VerificationOf(VerificationStatus.CouldNotVerify, VerificationFailureCodes.AzureError, "AuthorizationFailed"),
        });
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual(said, page.Find(Verification).TextContent.Contains("Nothing was marked failed.", StringComparison.Ordinal));
    }

    [TestMethod]
    public void AResultWithDifferencesAndResourcesAzureCouldNotCompareSaysBoth()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Run, mayMarkRun: true) with
        {
            LatestVerification = VerificationOf(VerificationStatus.CouldNotVerify, VerificationFailureCodes.NotComparable) with { DifferenceCount = 2, NotComparableCount = 3 },
        });
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.Contains("Differences found; 3 resources couldn't be compared.", page.Find(Verification).TextContent);
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Run, "Version 1 was marked as run.")]
    [DataRow(ChangeRequestStatus.Verified, "Verified: the check found Azure holds what version 1 deploys.")]
    [DataRow(ChangeRequestStatus.Failed, "Failed: the check found Azure differs from what version 1 deploys.")]
    public void AReaderWhoDoesNotSeeTheDeploymentSeesOnlyTheRequestsStatus(ChangeRequestStatus status, string expected)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: status, showsDeployment: false));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var panel = page.Find($"[data-testid={TestIds.RequestRun}]");
        Assert.AreEqual(expected, panel.QuerySelector(".note")!.TextContent.Trim());
        Assert.DoesNotContain("Nothing has checked the run yet", panel.TextContent);
        Assert.IsEmpty(page.FindAll(Verification));
    }
}
