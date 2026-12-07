using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// The request pages' reads and the scripts download (DOP-101), and the reason a rejection needs.
public sealed partial class ChangeRequestServiceTests
{
    private static readonly string LooksLikeAToken = "ghp_" + string.Concat(Enumerable.Range(0, 36).Select(i => "Qm7Xk2Vb9TzR4wLp"[(i * 7) % 16]));

    [TestMethod]
    [DataRow(null)]
    [DataRow("   ")]
    public async Task ARejectionWithoutAReasonIsRefusedAndRecordsNothing(string? reason)
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.Approvals(new RequestUser(Approver, AppRoles.Approver))
            .RejectAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, reason), CancellationToken.None));

        Assert.AreEqual($"{ChangeRequestErrorCodes.ReasonRequired}|{DomainErrorKind.Validation}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual($"Submitted|{auditBefore}", $"{setup.Request(requestId).Status}|{setup.Store.Audit.Count}");
    }

    [TestMethod]
    public async Task ARejectionReasonThatLooksLikeASecretIsRefusedRatherThanKeptInTheLedger()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var auditBefore = setup.Store.Audit.Count;

        var code = await CodeAsync(() => setup.Approvals(new RequestUser(Approver, AppRoles.Approver))
            .RejectAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, $"Use this token: {LooksLikeAToken}"), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.ReasonHoldsSecret, code);
        Assert.HasCount(auditBefore, setup.Store.Audit);
    }

    [TestMethod]
    public async Task ARejectionReasonLongerThanTheLimitIsRefused()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();

        var code = await CodeAsync(() => setup.Approvals(new RequestUser(Approver, AppRoles.Approver))
            .RejectAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, new string('x', ChangeRequestApprovals.ReasonMaxLength + 1)), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.ReasonTooLong, code);
        Assert.AreEqual(ChangeRequestStatus.Submitted, setup.Request(requestId).Status);
    }

    [TestMethod]
    public async Task TheRequesterReadsTheRejectionReasonInTheHistoryWithTheApproverUnnamed()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        await setup.Approvals(new RequestUser(Approver, AppRoles.Approver))
            .RejectAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, "  Use Standard_ZRS in production.  "), CancellationToken.None);

        var page = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None);

        var rejection = page.History.Single(entry => entry.Action == AuditEntry.ChangeRequestRejected);
        Assert.AreEqual($"Use Standard_ZRS in production.|{RequestActor.Other}", $"{rejection.Reason}|{rejection.Actor}");
        Assert.AreEqual(RequestActor.You, page.History[0].Actor);
        Assert.AreEqual(AuditEntry.ChangeRequestCreated, page.History[0].Action);
    }

    [TestMethod]
    public async Task TheFormOffersARequesterOnlyTheProjectsTheyAreAMemberOf()
    {
        var setup = new Setup();
        var other = Project.Create(Guid.NewGuid(), "payments", "Payments");
        FakeRequestStore.SetId(other, ProjectId + 1);
        setup.Store.Projects.Add(other);

        var requesterForm = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetFormAsync(CancellationToken.None);
        var approverForm = await setup.Views(new RequestUser(Outsider, AppRoles.Approver)).GetFormAsync(CancellationToken.None);
        var viewerForm = await setup.Views(new RequestUser(Outsider, AppRoles.Viewer)).GetFormAsync(CancellationToken.None);

        Assert.AreEqual("Billing", string.Join(",", requesterForm.Projects.Select(p => p.Name)));
        Assert.AreEqual(DeploymentFixture.EnvironmentId, requesterForm.Projects.Single().Environments.Single().EnvironmentId);
        Assert.AreEqual("Billing,Payments", string.Join(",", approverForm.Projects.Select(p => p.Name)));
        Assert.IsEmpty(viewerForm.Projects);
    }

    [TestMethod]
    public async Task ARequestOutsideTheReadersScopeReadsAsNotFound()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();

        var code = await CodeAsync(() => setup.Views(new RequestUser(Outsider, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.NotFound, code);
    }

    [TestMethod]
    public async Task AnotherMemberSeesTheRequestButNotItsValuesPreviewOrScripts()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();

        var otherMember = await setup.Views(new RequestUser(OtherMember, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None);
        var requester = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None);

        Assert.AreEqual("False|False|True|True", $"{otherMember.IsMine}|{otherMember.ShowsDeployment}|{otherMember.Deployment is null}|{otherMember.LatestPreview is null}");
        Assert.AreEqual("True|True", $"{requester.IsMine}|{requester.ShowsDeployment}");
        Assert.AreEqual(DeploymentFixture.AccountName, requester.Deployment!.Values["accountName"]);
        Assert.AreEqual(
            $"{DeploymentScriptGenerator.BashFileName},{DeploymentScriptGenerator.PowerShellFileName},template.json,params.json",
            string.Join(",", requester.Deployment.Script!.Files.Select(f => f.Name)));
        Assert.AreEqual(setup.Request(requestId).LatestBundleHash, requester.Deployment.Script.BundleHash);
    }

    [TestMethod]
    public async Task TheFirstApproverOfAProductionChangeIsToldTheyAlreadyApprovedIt()
    {
        var setup = new Setup(isProduction: true);
        var requestId = await setup.SubmittedAsync();
        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));

        var first = await setup.Views(new RequestUser(Approver, AppRoles.Approver)).GetPageAsync(requestId, CancellationToken.None);
        var second = await setup.Views(new RequestUser(SecondApprover, AppRoles.Approver)).GetPageAsync(requestId, CancellationToken.None);

        Assert.AreEqual("True|True|False", $"{first.Request.Summary.AwaitingSecondApproval}|{first.ApprovedLatest}|{second.ApprovedLatest}");
    }

    [TestMethod]
    public async Task ADownloadIsAuditedOnceForItsKeyAndHandsOutTheVersionsScripts()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var views = setup.Views(new RequestUser(Approver, AppRoles.Approver));
        var key = Guid.NewGuid();
        var auditBefore = setup.Store.Audit.Count;

        var first = await views.DownloadAsync(requestId, key, CancellationToken.None);
        var again = await views.DownloadAsync(requestId, key, CancellationToken.None);

        var downloads = setup.Store.Audit.Where(a => a.Action == AuditEntry.ChangeRequestScriptDownloaded).ToList();
        Assert.HasCount(auditBefore + 1, setup.Store.Audit);
        Assert.AreEqual($"{key}|{Approver}|{requestId}|1", $"{downloads.Single().CreationKey}|{downloads[0].ActorUserId}|{downloads[0].ChangeRequestId}|{downloads[0].ChangeRequestVersion}");
        Assert.AreEqual(setup.Request(requestId).LatestBundleHash, first.BundleHash);
        Assert.HasCount(4, again.Files);
    }

    [TestMethod]
    public async Task AMemberWhoDidNotRequestTheChangeMayNotDownloadItsScriptsAndNothingIsAudited()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.Views(new RequestUser(OtherMember, AppRoles.Requester)).DownloadAsync(requestId, Guid.NewGuid(), CancellationToken.None));

        Assert.AreEqual($"{AuthErrorCodes.Forbidden}|{DomainErrorKind.Forbidden}", $"{error.Code}|{error.Kind}");
        Assert.HasCount(auditBefore, setup.Store.Audit);
    }

    [TestMethod]
    public async Task AHiddenRequestsScriptsReadAsNotFound()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.Views(new RequestUser(Outsider, AppRoles.Requester)).DownloadAsync(requestId, Guid.NewGuid(), CancellationToken.None));

        Assert.AreEqual($"{ChangeRequestErrorCodes.NotFound}|{DomainErrorKind.NotFound}", $"{error.Code}|{error.Kind}");
    }

    [TestMethod]
    public async Task ScriptsAreNotHandedOutBeforeTheVersionHasAPreview()
    {
        var setup = new Setup();
        var requestId = await setup.DraftWithVersionAsync();
        var auditBefore = setup.Store.Audit.Count;

        var code = await CodeAsync(() => setup.Views(new RequestUser(Requester, AppRoles.Requester)).DownloadAsync(requestId, Guid.NewGuid(), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.ScriptUnavailable, code);
        Assert.HasCount(auditBefore, setup.Store.Audit);
    }

    [TestMethod]
    public async Task ScriptsThatNoLongerHashToTheVersionsBundleAreNeitherShownNorHandedOut()
    {
        var setup = new Setup();
        var requestId = await setup.DraftWithVersionAsync();
        setup.SucceededPreview(requestId, instanceName: "stother01");

        var page = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None);
        var code = await CodeAsync(() => setup.Views(new RequestUser(Requester, AppRoles.Requester)).DownloadAsync(requestId, Guid.NewGuid(), CancellationToken.None));

        Assert.AreEqual($"True|{ChangeRequestErrorCodes.ScriptsChanged}", $"{page.Deployment!.Script is null}|{page.Deployment.ScriptRefusalCode}");
        Assert.AreEqual(ChangeRequestErrorCodes.ScriptsChanged, code);
    }

    [TestMethod]
    [DataRow("stack-billing.e12.storage-private.stbilling01", "billing", "storage-private", "stbilling01")]
    [DataRow("not-a-stack", "", "", "")]
    public void AStackNameSplitsIntoProjectBlueprintAndInstance(string stackName, string project, string blueprint, string instance)
    {
        var parts = RequestStacks.Parts(stackName);

        Assert.AreEqual($"{project}|{blueprint}|{instance}", $"{parts.ProjectKey}|{parts.BlueprintKey}|{parts.InstanceName}");
    }
}
