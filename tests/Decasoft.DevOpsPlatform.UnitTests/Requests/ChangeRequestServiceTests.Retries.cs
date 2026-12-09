using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// Recovering a failed run (DOP-192): Retry approves the same version again with a new attempt, after its guards; Fix as new
// version adds a version that needs its own approval. Results of an earlier attempt's check no longer move the request.
public sealed partial class ChangeRequestServiceTests
{
    [TestMethod]
    public async Task RetryOnAFailedRequestApprovesTheSameVersionAgainWithNoNewDecision()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        var decisions = setup.Request(requestId).Decisions.Count;

        await RetryAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        var request = setup.Request(requestId);
        Assert.AreEqual($"{ChangeRequestStatus.Approved}|1|{decisions}", $"{request.Status}|{request.VersionCount}|{request.Decisions.Count}");
        Assert.AreEqual("1:1:True;1:2:False", string.Join(';', request.Runs.OrderBy(r => r.Attempt).Select(r => $"{r.VersionNumber}:{r.Attempt}:{r.MarkedAtUtc is not null}")));
    }

    [TestMethod]
    public async Task MarkAsRunAfterARetryMarksAttemptTwoAndQueuesItsVerification()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        await RetryAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        await MarkRunAsync(setup, requestId, new RequestUser(Approver, AppRoles.Approver));

        var request = setup.Request(requestId);
        var second = request.Runs.Single(r => r.Attempt == 2);
        Assert.AreEqual($"{ChangeRequestStatus.Run}|2|{Approver}", $"{request.Status}|{request.Runs.Count}|{second.MarkedByUserId}");
        Assert.AreEqual($"1|2|{VerificationStatus.Queued}", $"{Latest(setup).VersionNumber}|{Latest(setup).Attempt}|{Latest(setup).Status}");
    }

    [TestMethod]
    public async Task ARetryIsRefusedWhenTheApprovalsNoLongerMeetTheEnvironmentsProductionFlag()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        MoveEnvironment(setup, DeploymentFixture.Scope.ResourceGroupName, isProduction: true);

        var error = await CodeAsync(() => RetryAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));

        Assert.AreEqual(ChangeRequestErrorCodes.ApprovalsMissing, error);
        AssertStillFailed(setup, requestId);
    }

    [TestMethod]
    public async Task ARetryIsRefusedWhenTheRebuiltScriptsNoLongerHashToTheApprovedHash()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        SucceededPreviewOf(setup, requestId, Setup.Inputs(requestId, sku: "Standard_ZRS"));

        var error = await CodeAsync(() => RetryAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));

        Assert.AreEqual(ChangeRequestErrorCodes.ScriptsChanged, error);
        AssertStillFailed(setup, requestId);
    }

    [TestMethod]
    public async Task ARetryIsRefusedWhenTheEnvironmentMovedToAnotherResourceGroupAfterTheRun()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        MoveEnvironment(setup, "rg-billing-moved", isProduction: false);

        var error = await CodeAsync(() => RetryAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));

        Assert.AreEqual(ChangeRequestErrorCodes.DeploymentMismatch, error);
        AssertStillFailed(setup, requestId);
    }

    [TestMethod]
    public async Task ARetryIsRefusedWhileAnotherRequestHoldsTheStack()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        await setup.CreatedAsync();

        var error = await CodeAsync(() => RetryAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));

        Assert.AreEqual(ChangeRequestErrorCodes.StackHasOpenRequest, error);
        AssertStillFailed(setup, requestId);
    }

    [TestMethod]
    public async Task ARetryIsRefusedWhenAnotherRequestWasRunOnTheStackAfterThisOne()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        setup.Time.Advance(TimeSpan.FromMinutes(5));
        var newer = await setup.ApprovedAsync();
        await MarkRunAsync(setup, newer, new RequestUser(Requester, AppRoles.Requester));

        var error = await CodeAsync(() => RetryAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));

        Assert.AreEqual(ChangeRequestErrorCodes.NewerRunOnStack, error);
        AssertStillFailed(setup, requestId);
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Draft)]
    [DataRow(ChangeRequestStatus.Submitted)]
    [DataRow(ChangeRequestStatus.Run)]
    [DataRow(ChangeRequestStatus.Cancelled)]
    public async Task ARetryOnARequestThatIsNotFailedIsRefused(ChangeRequestStatus status)
    {
        var setup = new Setup();
        var requestId = await RequestInAsync(setup, status);
        var version = setup.Request(requestId).Version;

        var error = await CodeAsync(() => RetryAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));

        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, error);
        Assert.AreEqual($"{status}|{version}", $"{setup.Request(requestId).Status}|{setup.Request(requestId).Version}");
    }

    [TestMethod]
    [DataRow(OtherMember, AppRoles.Viewer)]
    [DataRow(OtherMember, AppRoles.Requester)]
    public async Task ARetryByAViewerOrARequesterWhoDidNotMakeTheRequestIsRefused(int userId, string role)
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => RetryAsync(setup, requestId, new RequestUser(userId, role)));

        Assert.AreEqual($"{AuthErrorCodes.Forbidden}|{DomainErrorKind.Forbidden}", $"{error.Code}|{error.Kind}");
        AssertStillFailed(setup, requestId);
    }

    [TestMethod]
    public async Task TheRetryWritesItsAuditEntryBeforeTheStatusChangeIsSavedAndHoldsTheEnvironment()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        var key = Guid.NewGuid();
        var savesBefore = setup.Store.Saves.Count;
        var environmentVersion = setup.Environment.Version;

        await setup.Runs(new RequestUser(Approver, AppRoles.Approver)).RetryAsync(new(key, requestId, setup.Request(requestId).Version), CancellationToken.None);

        var entry = setup.Store.Audit.Single(a => a.Action == AuditEntry.ChangeRequestRetried);
        Assert.AreEqual($"{key}|{Approver}|{requestId}|1", $"{entry.CreationKey}|{entry.ActorUserId}|{entry.ChangeRequestId}|{entry.ChangeRequestVersion}");
        var savesOfTheRetry = setup.Store.Saves.Skip(savesBefore).Where(save => save.Requests.Contains((requestId, ChangeRequestStatus.Approved))).ToList();
        Assert.IsTrue(savesOfTheRetry.All(save => save.InTransaction));
        Assert.Contains(AuditEntry.ChangeRequestRetried, savesOfTheRetry[0].AuditActions);
        Assert.AreEqual(environmentVersion + 1, setup.Environment.Version, "The reopened request holds the environment.");
    }

    [TestMethod]
    public async Task ARetryRepeatedWithItsKeyOrWhoseCommitAnswerWasLostLeavesOneAttemptAndOneAuditEntry()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        var command = new ChangeRequestStepCommand(Guid.NewGuid(), requestId, setup.Request(requestId).Version);
        var runs = setup.Runs(new RequestUser(Requester, AppRoles.Requester));

        setup.Store.LoseNextCommitAnswer = true;
        await runs.RetryAsync(command, CancellationToken.None);
        await runs.RetryAsync(command, CancellationToken.None);

        Assert.AreEqual($"{ChangeRequestStatus.Approved}|2", $"{setup.Request(requestId).Status}|{setup.Request(requestId).Runs.Count}");
        Assert.AreEqual(1, setup.Store.Audit.Count(a => a.Action == AuditEntry.ChangeRequestRetried));
    }

    [TestMethod]
    public async Task FixAsNewVersionOnAFailedRequestAddsTheNextVersionToTheSameRequestAsADraft()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);

        var number = await FixAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        Assert.AreEqual($"2|{ChangeRequestStatus.Draft}|2", $"{number}|{setup.Request(requestId).Status}|{setup.Request(requestId).VersionCount}");
        Assert.AreEqual(1, setup.Store.Audit.Count(a => a.Action == AuditEntry.ChangeRequestVersionAdded && a.ChangeRequestVersion == 2));
    }

    [TestMethod]
    public async Task MarkAsRunOnAVersionMadeByFixIsRefusedUntilThatVersionIsApproved()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        await FixAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        var draft = await CodeAsync(() => MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));
        SucceededPreviewOf(setup, requestId, Setup.Inputs(requestId, sku: "Standard_ZRS"));
        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).SubmitAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);
        var submitted = await CodeAsync(() => MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));
        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));
        await MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        Assert.AreEqual($"{ChangeRequestErrorCodes.NotAllowedInStatus}|{ChangeRequestErrorCodes.NotAllowedInStatus}", $"{draft}|{submitted}");
        Assert.AreEqual("1:1;2:1", string.Join(';', setup.Request(requestId).Runs.OrderBy(r => r.VersionNumber).Select(r => $"{r.VersionNumber}:{r.Attempt}")));
    }

    [TestMethod]
    public async Task FixAsNewVersionByAPersonWhoIsNotTheRequesterIsRefused()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);

        var error = await CodeAsync(() => FixAsync(setup, requestId, new RequestUser(Approver, AppRoles.Admin)));

        Assert.AreEqual(ChangeRequestErrorCodes.NotRequester, error);
        AssertStillFailed(setup, requestId);
    }

    [TestMethod]
    public async Task FixAsNewVersionIsRefusedWhileAnotherRequestHoldsTheStackAndHoldsTheEnvironmentWhenItPasses()
    {
        var setup = new Setup();
        var blocked = await FailedAsync(setup);
        var other = await setup.CreatedAsync();

        var error = await CodeAsync(() => FixAsync(setup, blocked, new RequestUser(Requester, AppRoles.Requester)));
        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).CancelAsync(new(Guid.NewGuid(), other, setup.Request(other).Version), CancellationToken.None);
        var environmentVersion = setup.Environment.Version;
        await FixAsync(setup, blocked, new RequestUser(Requester, AppRoles.Requester));

        Assert.AreEqual(ChangeRequestErrorCodes.StackHasOpenRequest, error);
        Assert.AreEqual($"{ChangeRequestStatus.Draft}|{environmentVersion + 1}", $"{setup.Request(blocked).Status}|{setup.Environment.Version}");
    }

    [TestMethod]
    public async Task AVerificationResultThatArrivesAfterARetryLeavesTheRequestApproved()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        await VerifyAgainAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));
        var earlier = Latest(setup);
        await RetryAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        setup.Reader.Changes = [new(Storage, PreviewChangeKind.NoChange, [])];
        await setup.PassAsync();

        Assert.AreEqual($"{VerificationStatus.Verified}|{ChangeRequestStatus.Approved}", $"{earlier.Status}|{setup.Request(requestId).Status}");
    }

    [TestMethod]
    public async Task AVerificationResultThatArrivesAfterAFixLeavesTheRequestInDraft()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        await VerifyAgainAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));
        var earlier = Latest(setup);
        await FixAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        setup.Reader.Changes = [new(Storage, PreviewChangeKind.NoChange, [])];
        await setup.PassAsync();

        Assert.AreEqual($"{VerificationStatus.Verified}|{ChangeRequestStatus.Draft}", $"{earlier.Status}|{setup.Request(requestId).Status}");
    }

    [TestMethod]
    public async Task MarkAsRunAfterARetryWaitsForACheckOfTheEarlierAttemptThatIsStillOpen()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        await VerifyAgainAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));
        await RetryAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        var waiting = await CodeAsync(() => MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.NoChange, [])];
        await setup.PassAsync();
        await MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        Assert.AreEqual(VerificationErrorCodes.OpenExists, waiting);
        Assert.AreEqual($"{ChangeRequestStatus.Run}|2|{VerificationStatus.Queued}", $"{setup.Request(requestId).Status}|{Latest(setup).Attempt}|{Latest(setup).Status}");
    }

    [TestMethod]
    public async Task TheFailedRequestsAReaderMayRetryAreListedToRecover()
    {
        var setup = new Setup();
        var failed = await FailedAsync(setup);
        await setup.ApproveAsync(await setup.SubmittedAsync(instanceName: "stbilling02"), new RequestUser(Approver, AppRoles.Approver));

        var requester = await setup.Runs(new RequestUser(Requester, AppRoles.Requester)).ListToRecoverAsync(CancellationToken.None);
        var approver = await setup.Runs(new RequestUser(Outsider, AppRoles.Approver)).ListToRecoverAsync(CancellationToken.None);
        var other = await setup.Runs(new RequestUser(OtherMember, AppRoles.Requester)).ListToRecoverAsync(CancellationToken.None);
        var viewer = await setup.Runs(new RequestUser(Requester, AppRoles.Viewer)).ListToRecoverAsync(CancellationToken.None);

        Assert.AreEqual($"{failed}|{failed}", $"{string.Join(',', requester.Requests.Select(r => r.ChangeRequestId))}|{string.Join(',', approver.Requests.Select(r => r.ChangeRequestId))}");
        Assert.IsEmpty(other.Requests);
        Assert.IsEmpty(viewer.Requests);
    }

    private static Task RetryAsync(Setup setup, int requestId, RequestUser user) =>
        setup.Runs(user).RetryAsync(new(Guid.NewGuid(), requestId, setup.Store.Requests.SingleOrDefault(r => r.Id == requestId)?.Version ?? 0), CancellationToken.None);

    private static Task<int> FixAsync(Setup setup, int requestId, RequestUser user) =>
        setup.Drafts(user).AddVersionAsync(
            new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), Setup.Inputs(requestId, sku: "Standard_ZRS"), StackSettings.Default, CancellationToken.None);

    // The version's latest preview, storing the deployment its scripts are built from.
    private static void SucceededPreviewOf(Setup setup, int requestId, DeploymentInputs inputs)
    {
        var request = setup.Request(requestId);
        var run = PreviewRun.Queue(Guid.NewGuid(), requestId, request.VersionCount, request.LatestBundleHash!, request.RequesterUserId, PreviewDeployment.Write(inputs, StackSettings.Default), At);
        setup.Store.AddRun(run);
        run.Start(run.Version, Guid.NewGuid(), At);
        run.Succeed(run.Version, [], At);
    }

    private static void AssertStillFailed(Setup setup, int requestId)
    {
        var request = setup.Request(requestId);
        Assert.AreEqual($"{ChangeRequestStatus.Failed}|1|1", $"{request.Status}|{request.VersionCount}|{request.Runs.Count}");
        Assert.IsEmpty(setup.Store.Audit.Where(a => a.Action == AuditEntry.ChangeRequestRetried));
    }

    // As if the environment changed while the request was failed, which the environment edit allows: Failed is not open.
    private static void MoveEnvironment(Setup setup, string resourceGroup, bool isProduction)
    {
        var project = Project.Create(Guid.NewGuid(), DeploymentFixture.ProjectKey, "Billing");
        FakeRequestStore.SetId(project, ProjectId);
        var moved = project.AddEnvironment(
            project.Version, Guid.NewGuid(), DeploymentFixture.EnvironmentName, DeploymentFixture.Subscription, resourceGroup, EnvironmentKind.Dev, isProduction);
        FakeRequestStore.SetId(moved, DeploymentFixture.EnvironmentId);
        setup.Store.Environments[setup.Store.Environments.IndexOf(setup.Environment)] = moved;
    }
}
