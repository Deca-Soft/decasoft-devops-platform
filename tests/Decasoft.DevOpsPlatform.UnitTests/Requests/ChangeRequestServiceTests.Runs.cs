using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// Mark as run (DOP-190): who may, the approvals counted again at that moment, and the run, audit and event it leaves.
public sealed partial class ChangeRequestServiceTests
{
    [TestMethod]
    public async Task MarkAsRunOnAnApprovedRequestLeavesItInRun()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();

        await MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        Assert.AreEqual(ChangeRequestStatus.Run, setup.Request(requestId).Status);
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Draft)]
    [DataRow(ChangeRequestStatus.Submitted)]
    [DataRow(ChangeRequestStatus.Cancelled)]
    [DataRow(ChangeRequestStatus.Run)]
    public async Task MarkAsRunOnARequestThatIsNotApprovedIsRefusedAndChangesNothing(ChangeRequestStatus status)
    {
        var setup = new Setup();
        var requestId = await RequestInAsync(setup, status);
        var auditBefore = setup.Store.Audit.Count;
        var version = setup.Request(requestId).Version;

        var error = await CodeAsync(() => MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));

        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, error);
        Assert.AreEqual($"{status}|{version}|{auditBefore}", $"{setup.Request(requestId).Status}|{setup.Request(requestId).Version}|{setup.Store.Audit.Count}");
    }

    [TestMethod]
    public async Task MarkAsRunWithAStaleExpectedVersionIsAConflict()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var stale = setup.Request(requestId).Version - 1;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.Runs(new RequestUser(Requester, AppRoles.Requester))
            .MarkRunAsync(new(Guid.NewGuid(), requestId, stale), CancellationToken.None));

        Assert.AreEqual($"{ChangeRequestErrorCodes.VersionConflict}|{DomainErrorKind.Conflict}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual(ChangeRequestStatus.Approved, setup.Request(requestId).Status);
        Assert.IsEmpty(setup.Request(requestId).Runs);
    }

    [TestMethod]
    public async Task TheRequesterMarksTheirOwnApprovedRequestAsRun()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();

        await MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        var run = Assert.ContainsSingle(setup.Request(requestId).Runs);
        Assert.AreEqual($"{Requester}|1|1|{At}", $"{run.MarkedByUserId}|{run.VersionNumber}|{run.Attempt}|{run.MarkedAtUtc}");
    }

    [TestMethod]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Admin)]
    public async Task AnApprovingRoleWhoseScopeSeesTheRequestMarksItAsRun(string role)
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();

        await MarkRunAsync(setup, requestId, new RequestUser(Outsider, role));

        Assert.AreEqual($"Run|{Outsider}", $"{setup.Request(requestId).Status}|{Assert.ContainsSingle(setup.Request(requestId).Runs).MarkedByUserId}");
    }

    [TestMethod]
    public async Task AViewerIsRefusedBeforeAnythingIsRead()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var commits = setup.Store.Commits;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => MarkRunAsync(setup, requestId, new RequestUser(OtherMember, AppRoles.Viewer)));

        Assert.AreEqual($"{AuthErrorCodes.Forbidden}|{DomainErrorKind.Forbidden}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual($"Approved|{commits}", $"{setup.Request(requestId).Status}|{setup.Store.Commits}");
    }

    [TestMethod]
    public async Task ARequesterWhoDidNotMakeTheRequestIsRefused()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => MarkRunAsync(setup, requestId, new RequestUser(OtherMember, AppRoles.Requester)));

        Assert.AreEqual($"{AuthErrorCodes.Forbidden}|{DomainErrorKind.Forbidden}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual(ChangeRequestStatus.Approved, setup.Request(requestId).Status);
        Assert.IsEmpty(setup.Store.Audit.Where(a => a.Action == AuditEntry.ChangeRequestMarkedRun));
    }

    [TestMethod]
    public async Task ARequestOutsideThePersonsScopeReadsAsNotFound()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();

        var outsider = await CodeAsync(() => MarkRunAsync(setup, requestId, new RequestUser(Outsider, AppRoles.Requester)));
        var missing = await CodeAsync(() => MarkRunAsync(setup, requestId + 100, new RequestUser(Outsider, AppRoles.Approver)));

        Assert.AreEqual($"{ChangeRequestErrorCodes.NotFound}|{ChangeRequestErrorCodes.NotFound}", $"{outsider}|{missing}");
        Assert.AreEqual(ChangeRequestStatus.Approved, setup.Request(requestId).Status);
    }

    [TestMethod]
    public async Task AVersionWithOneApprovalIsNotMarkedAsRunOnceItsEnvironmentIsProduction()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        MakeProductionNow(setup);
        var version = setup.Request(requestId).Version;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));

        Assert.AreEqual($"{ChangeRequestErrorCodes.ApprovalsMissing}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual($"Approved|{version}|0", $"{setup.Request(requestId).Status}|{setup.Request(requestId).Version}|{setup.Request(requestId).Runs.Count}");
        Assert.IsEmpty(setup.Store.Audit.Where(a => a.Action == AuditEntry.ChangeRequestMarkedRun));
    }

    [TestMethod]
    public async Task AProductionVersionWithTwoApprovalsIsMarkedAsRun()
    {
        var setup = new Setup(isProduction: true);
        var requestId = await setup.SubmittedAsync();
        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));
        await setup.ApproveAsync(requestId, new RequestUser(SecondApprover, AppRoles.BackupApprover));

        await MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        Assert.AreEqual(ChangeRequestStatus.Run, setup.Request(requestId).Status);
    }

    [TestMethod]
    public async Task TheAuditEntryNamesWhoMarkedTheRequestAsRunWithTheCommandKey()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var key = Guid.NewGuid();

        await setup.Runs(new RequestUser(Approver, AppRoles.Approver)).MarkRunAsync(new(key, requestId, setup.Request(requestId).Version), CancellationToken.None);

        var entry = setup.Store.Audit.Single(a => a.Action == AuditEntry.ChangeRequestMarkedRun);
        var hash = setup.Request(requestId).LatestBundleHash;
        Assert.AreEqual($"{key}|{Approver}|{requestId}|1|{hash}", $"{entry.CreationKey}|{entry.ActorUserId}|{entry.ChangeRequestId}|{entry.ChangeRequestVersion}|{entry.BundleHash}");
        Assert.AreEqual(key, Assert.ContainsSingle(setup.Request(requestId).Runs).CreationKey);
    }

    [TestMethod]
    public async Task TheAuditEntryIsAddedBeforeTheStatusChangeIsSavedInTheSameTransaction()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var savesBefore = setup.Store.Saves.Count;
        var commitsBefore = setup.Store.Commits;

        await MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        var savesOfTheRun = setup.Store.Saves.Skip(savesBefore).Where(save => save.Requests.Contains((requestId, ChangeRequestStatus.Run))).ToList();
        Assert.IsNotEmpty(savesOfTheRun);
        Assert.IsTrue(savesOfTheRun.All(save => save.InTransaction), "The status change is saved only inside the command's transaction.");
        Assert.Contains(AuditEntry.ChangeRequestMarkedRun, savesOfTheRun[0].AuditActions, "The audit entry is added before the status change is first saved.");
        Assert.AreEqual(commitsBefore + 1, setup.Store.Commits, "One transaction.");
    }

    [TestMethod]
    public async Task AMarkAsRunRepeatedWithItsKeyChangesNothingTheSecondTime()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var command = new ChangeRequestStepCommand(Guid.NewGuid(), requestId, setup.Request(requestId).Version);
        var runs = setup.Runs(new RequestUser(Requester, AppRoles.Requester));

        await runs.MarkRunAsync(command, CancellationToken.None);
        var version = setup.Request(requestId).Version;
        setup.Published.Clear();
        await runs.MarkRunAsync(command, CancellationToken.None);

        Assert.AreEqual($"Run|{version}|1", $"{setup.Request(requestId).Status}|{setup.Request(requestId).Version}|{setup.Request(requestId).Runs.Count}");
        Assert.AreEqual(1, setup.Store.Audit.Count(a => a.CreationKey == command.CommandKey));
        Assert.IsEmpty(setup.Published, "A separate repeat publishes nothing: its first call did.");
    }

    [TestMethod]
    public async Task AMarkAsRunWhoseKeyAnotherCommandUsedIsRefused()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var usedKey = setup.Store.Audit.Single(a => a.Action == AuditEntry.ChangeRequestApproved).CreationKey;

        var error = await CodeAsync(() => setup.Runs(new RequestUser(Requester, AppRoles.Requester))
            .MarkRunAsync(new(usedKey, requestId, setup.Request(requestId).Version), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.CreationKeyInUse, error);
        Assert.AreEqual(ChangeRequestStatus.Approved, setup.Request(requestId).Status);
    }

    // Two people marking at the same moment both read the request approved; the one whose save meets the other's run reloads.
    [TestMethod]
    public async Task AMarkAsRunThatMeetsAnotherPersonsRunOfTheSameVersionIsAVersionConflict()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        setup.Published.Clear();
        setup.Store.DuplicateOnNextCommit = true;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => MarkRunAsync(setup, requestId, new RequestUser(Approver, AppRoles.Approver)));

        Assert.AreEqual($"{ChangeRequestErrorCodes.VersionConflict}|{DomainErrorKind.Conflict}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual($"Approved|0", $"{setup.Request(requestId).Status}|{setup.Request(requestId).Runs.Count}");
        Assert.IsEmpty(setup.Store.Audit.Where(a => a.Action == AuditEntry.ChangeRequestMarkedRun));
        Assert.IsEmpty(setup.Published, "Nothing committed, so nothing is told.");
    }

    [TestMethod]
    public async Task AMarkAsRunTellsOpenPagesOnceItCommitsAndAgainWhenItsLostCommitRunsAgain()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        setup.Published.Clear();

        setup.Store.LoseNextCommitAnswer = true;
        await MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        var request = setup.Request(requestId);
        Assert.AreEqual($"Run|1|1", $"{request.Status}|{request.Runs.Count}|{setup.Store.Audit.Count(a => a.Action == AuditEntry.ChangeRequestMarkedRun)}");
        Assert.AreEqual(
            $"{RequestEventKind.RequestChanged}|{requestId}|{request.Version}|{Requester}",
            string.Join(';', setup.Published.Select(e => $"{e.Kind}|{e.ChangeRequestId}|{e.Version}|{e.RequesterUserId}")));
    }

    [TestMethod]
    public async Task TheRequesterIsListedTheirOwnApprovedRequestsToMarkAsRunAndAnApproverEveryOneTheySee()
    {
        var setup = new Setup();
        var mine = await setup.ApprovedAsync();
        var others = await setup.SubmittedAsync(new RequestUser(OtherMember, AppRoles.Requester), instanceName: "stbilling02");
        await setup.ApproveAsync(others, new RequestUser(Approver, AppRoles.Approver));
        await setup.SubmittedAsync(instanceName: "stbilling03");

        var requester = await setup.Runs(new RequestUser(Requester, AppRoles.Requester)).ListReadyToMarkAsync(CancellationToken.None);
        var approver = await setup.Runs(new RequestUser(Outsider, AppRoles.BackupApprover)).ListReadyToMarkAsync(CancellationToken.None);
        var viewer = await setup.Runs(new RequestUser(Requester, AppRoles.Viewer)).ListReadyToMarkAsync(CancellationToken.None);
        var outsider = await setup.Runs(new RequestUser(Outsider, AppRoles.Requester)).ListReadyToMarkAsync(CancellationToken.None);

        Assert.AreEqual($"{mine}", string.Join(',', requester.Requests.Select(r => r.ChangeRequestId)));
        Assert.AreEqual($"{mine},{others}", string.Join(',', approver.Requests.Select(r => r.ChangeRequestId)), "Oldest first.");
        Assert.AreEqual($"{Requester}|{Outsider}", $"{requester.UserId}|{approver.UserId}");
        Assert.IsEmpty(viewer.Requests);
        Assert.IsEmpty(outsider.Requests);
    }

    [TestMethod]
    public async Task ThePageOffersMarkAsRunToTheRequesterAndToAnApprovingRoleOnly()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();

        var offered = new[]
        {
            new RequestUser(Requester, AppRoles.Requester),
            new RequestUser(OtherMember, AppRoles.Requester),
            new RequestUser(Approver, AppRoles.Approver),
            new RequestUser(Outsider, AppRoles.BackupApprover),
            new RequestUser(Outsider, AppRoles.Admin),
        }.Select(async user => (await setup.Views(user).GetPageAsync(requestId, CancellationToken.None)).MayMarkRun);

        Assert.AreEqual("True|False|True|True|True", string.Join('|', await Task.WhenAll(offered)));
    }

    private static Task MarkRunAsync(Setup setup, int requestId, RequestUser user) =>
        setup.Runs(user).MarkRunAsync(new(Guid.NewGuid(), requestId, setup.Store.Requests.SingleOrDefault(r => r.Id == requestId)?.Version ?? 0), CancellationToken.None);

    private static async Task<int> RequestInAsync(Setup setup, ChangeRequestStatus status)
    {
        switch (status)
        {
            case ChangeRequestStatus.Draft:
                return await setup.DraftWithVersionAsync();
            case ChangeRequestStatus.Submitted:
                return await setup.SubmittedAsync();
            case ChangeRequestStatus.Cancelled:
                var cancelled = await setup.ApprovedAsync();
                await setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).CancelAsync(new(Guid.NewGuid(), cancelled, setup.Request(cancelled).Version), CancellationToken.None);
                return cancelled;
            case ChangeRequestStatus.Run:
                var run = await setup.ApprovedAsync();
                await MarkRunAsync(setup, run, new RequestUser(Requester, AppRoles.Requester));
                return run;
            default:
                throw new ArgumentOutOfRangeException(nameof(status), status, null);
        }
    }

    // As if the flag had changed under the open request, which the environment edit refuses today: the recount must still hold.
    private static void MakeProductionNow(Setup setup)
    {
        var project = Project.Create(Guid.NewGuid(), DeploymentFixture.ProjectKey, "Billing");
        FakeRequestStore.SetId(project, ProjectId);
        var production = project.AddEnvironment(
            project.Version, Guid.NewGuid(), DeploymentFixture.EnvironmentName, DeploymentFixture.Subscription, DeploymentFixture.Scope.ResourceGroupName, EnvironmentKind.Dev, isProduction: true);
        FakeRequestStore.SetId(production, DeploymentFixture.EnvironmentId);
        setup.Store.Environments[setup.Store.Environments.IndexOf(setup.Environment)] = production;
    }
}
