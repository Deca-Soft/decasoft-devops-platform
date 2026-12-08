using Bunit;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// The run panel's verification (DOP-191): each state, the differences it lists, Verify again, and a result that arrives by push.
public sealed partial class RequestPagesTests
{
    private const string Verification = $"[data-testid={TestIds.RequestVerification}]";
    private const string VerifyAgain = $"[data-testid={TestIds.RequestVerifyAgain}]";
    private const string Resource = "/subscriptions/x/resourceGroups/rg-billing-dev/providers/Microsoft.Storage/storageAccounts/stbilling01";

    [TestMethod]
    [DataRow(VerificationStatus.Queued, null, null, "is waiting to start")]
    [DataRow(VerificationStatus.Running, null, null, "Checking Azure against what v1 deploys")]
    [DataRow(VerificationStatus.NotFinished, VerificationNotFinishedReasons.NotStarted, null, "didn't start before it expired, so nothing was checked")]
    [DataRow(VerificationStatus.NotFinished, VerificationNotFinishedReasons.Interrupted, null, "was stopped before it finished, so nothing was checked")]
    [DataRow(VerificationStatus.CouldNotVerify, VerificationFailureCodes.AzureError, "InvalidTemplateDeployment", "couldn't be checked: Azure refused the check (InvalidTemplateDeployment). Nothing was marked failed.")]
    [DataRow(VerificationStatus.CouldNotVerify, VerificationFailureCodes.IdentityUnavailable, null, "couldn't sign in to Azure")]
    [DataRow(VerificationStatus.CouldNotVerify, VerificationFailureCodes.NotComparable, null, "Azure couldn't compare 1 resource of the template")]
    [DataRow(VerificationStatus.Verified, null, null, "Verified: Azure holds what v1 deploys.")]
    [DataRow(VerificationStatus.Differences, null, null, "Failed: 1 resource differs from what v1 deploys.")]
    public void TheRunPanelShowsEachStateOfTheLatestVerification(VerificationStatus status, string? code, string? azureCode, string expected)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Run, mayMarkRun: true) with
        {
            LatestVerification = VerificationOf(status, code, azureCode),
        });
        using var context = CreateContext();

        var page = RenderDetail(context);

        var shown = page.Find(Verification);
        Assert.AreEqual(status.ToString(), shown.GetAttribute("data-status"));
        Assert.Contains(expected, shown.TextContent);
    }

    [TestMethod]
    public void AFailedVerificationListsItsDifferencesTheResourcesNotComparedAndTheDeploymentsPartialState()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Failed, mayMarkRun: true) with
        {
            LatestVerification = VerificationOf(VerificationStatus.Differences) with
            {
                NotComparedCount = 4,
                StackFound = true,
                StackProvisioningState = "failed",
                AppliedCount = 1,
                FailedCount = 1,
                StackResources = [new(Resource + "/blobServices/default", StackResourceState.Failed, "Conflict"), new(Resource, StackResourceState.Applied, null)],
            },
        });
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual(
            $"{Resource} differs: properties.minimumTlsVersion (changed)",
            page.Find($"[data-testid={TestIds.RequestVerificationChanges}] li").TextContent.Trim());
        Assert.AreEqual("4 resources outside the request were not compared.", page.Find($"[data-testid={TestIds.RequestVerificationNotCompared}]").TextContent.Trim());
        Assert.AreEqual("Deployment stack: failed · 1 applied · 1 failed.", page.Find($"[data-testid={TestIds.RequestVerificationStack}]").TextContent.Trim());
        Assert.Contains($"{Resource}/blobServices/default failed to apply (Conflict)", page.Find(Verification).TextContent);
        Assert.Contains("Template hash not checked", page.Find($"[data-testid={TestIds.RequestVerificationTemplateHash}]").TextContent);
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Run, VerificationStatus.CouldNotVerify, true)]
    [DataRow(ChangeRequestStatus.Failed, VerificationStatus.Differences, true)]
    [DataRow(ChangeRequestStatus.Run, VerificationStatus.Queued, false)]
    [DataRow(ChangeRequestStatus.Run, VerificationStatus.Running, false)]
    [DataRow(ChangeRequestStatus.Verified, VerificationStatus.Verified, false)]
    public void VerifyAgainIsOfferedOnARunOrFailedRequestWhileNoCheckWaits(ChangeRequestStatus status, VerificationStatus latest, bool offered)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: status, mayMarkRun: true) with { LatestVerification = VerificationOf(latest) });
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.HasCount(offered ? 1 : 0, page.FindAll(VerifyAgain));
    }

    [TestMethod]
    public void VerifyAgainIsNotOfferedToAPersonTheServiceWouldRefuse()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Failed, mayMarkRun: false) with
        {
            LatestVerification = VerificationOf(VerificationStatus.Differences),
        });
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll(VerifyAgain));
        Assert.HasCount(1, page.FindAll(Verification), "The result still shows.");
    }

    [TestMethod]
    public void VerifyAgainSendsTheCommandForTheRequestAsTheReaderSawIt()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Failed, mayMarkRun: true) with
        {
            LatestVerification = VerificationOf(VerificationStatus.Differences),
        });
        Runner.Answer<ChangeRequestRuns, bool>(true);
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find(VerifyAgain).Click();
        WaitForTheDispatcher(page);

        var command = Assert.ContainsSingle(Runner.CallsTo<ChangeRequestRuns, bool>()).Captured.OfType<ChangeRequestStepCommand>().Single();
        Assert.AreEqual($"{RequestId}|{RequestVersion}", $"{command.ChangeRequestId}|{command.ExpectedVersion}");
        page.WaitForAssertion(() => Assert.AreEqual("Verification queued.", page.Find($"[data-testid={TestIds.RequestNotice}]").TextContent.Trim()));
    }

    [TestMethod]
    public void AnOpenPageShowsTheVerificationsResultByPushWithNoReload()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Run, mayMarkRun: true) with
        {
            LatestVerification = VerificationOf(VerificationStatus.Running),
        });
        using var context = CreateContext();
        var page = RenderDetail(context);
        var address = context.Services.GetRequiredService<NavigationManager>().Uri;
        Assert.AreEqual(nameof(VerificationStatus.Running), page.Find(Verification).GetAttribute("data-status"), "Arranged: the check runs.");

        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Verified, mayMarkRun: true) with
        {
            LatestVerification = VerificationOf(VerificationStatus.Verified),
        });
        RequestEvents.PublishVerificationChanged(RequestId);
        WaitForTheDispatcher(page);

        page.WaitForAssertion(() => Assert.AreEqual(nameof(VerificationStatus.Verified), page.Find(Verification).GetAttribute("data-status")));
        Assert.AreEqual(address, context.Services.GetRequiredService<NavigationManager>().Uri);
    }

    private static RunVerificationDto VerificationOf(VerificationStatus status, string? failureCode = null, string? azureErrorCode = null)
    {
        var finished = status is not (VerificationStatus.Queued or VerificationStatus.Running);
        var recorded = status is VerificationStatus.Verified or VerificationStatus.Differences;
        return new RunVerificationDto(
            RunVerificationId: 5,
            VersionNumber: 1,
            Attempt: 1,
            status,
            Now,
            Now.AddMinutes(15),
            finished ? Now.AddMinutes(1) : null,
            DifferenceCount: status == VerificationStatus.Differences ? 1 : 0,
            NotComparableCount: failureCode == VerificationFailureCodes.NotComparable ? 1 : 0,
            NotComparedCount: 0,
            ChangesOmitted: 0,
            Changes: status == VerificationStatus.Differences ? [new(Resource, PreviewChangeKind.Modify, "properties.minimumTlsVersion", PropertyChangeKind.Modify)] : [],
            StackFound: recorded ? true : null,
            StackProvisioningState: recorded ? "succeeded" : null,
            AppliedCount: recorded ? 1 : 0,
            FailedCount: 0,
            StackResourcesOmitted: 0,
            StackResources: [],
            TemplateHashCheck: recorded ? TemplateHashChecks.NotChecked : null,
            failureCode,
            azureErrorCode);
    }
}
