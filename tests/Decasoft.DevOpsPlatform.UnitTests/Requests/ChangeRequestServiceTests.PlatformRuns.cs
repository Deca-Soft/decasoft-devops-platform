using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Settings;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.UnitTests.Blueprints;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Decasoft.DevOpsPlatform.UnitTests.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// DOP-170: Run by the platform. Who may press it, the switch read at run time, the bundle and Azure checked at the last moment,
// the audit before the deployment, and the verification after it.
public sealed partial class ChangeRequestServiceTests
{
    private const string StorageId = "/subscriptions/0b1f6471-1bf0-4dda-aec3-111122223333/resourceGroups/rg-billing-dev/providers/Microsoft.Storage/storageAccounts/stbilling01";

    [TestMethod]
    public async Task RunQueuesTheRunAndReturnsBeforeAzureIsCalled()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);

        await RunAsync(setup, platform, requestId);

        var run = Assert.ContainsSingle(setup.Request(requestId).Runs);
        var queued = Assert.ContainsSingle(setup.Store.PlatformRuns);
        Assert.AreEqual($"Run|{ChangeRequestRunKind.Platform}|{Approver}", $"{setup.Request(requestId).Status}|{run.Kind}|{run.MarkedByUserId}");
        Assert.AreEqual($"{PlatformRunStatus.Queued}|{Approver}|{run.Attempt}", $"{queued.Status}|{queued.RequestedByUserId}|{queued.Attempt}");
        Assert.IsEmpty(setup.Azure.Sent, "The click only queues: the job deploys.");
        Assert.AreEqual(1, setup.Trigger.Requests, "The job is woken once the start committed.");
    }

    [TestMethod]
    public async Task ThePassSendsTheApprovedBundleOnceAndTheNextOneRecordsAzuresSuccessAndQueuesTheCheck()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        var approvedHash = setup.Request(requestId).LatestBundleHash;
        await RunAsync(setup, platform, requestId);

        var first = await setup.PassAsync();
        var deploying = Assert.ContainsSingle(setup.Store.PlatformRuns);
        var sentWhileDeploying = $"{deploying.Status}|{deploying.DeploymentSentAtUtc is not null}|{first.RetryAtUtc == setup.Time.GetUtcNow() + PlatformRun.PollInterval}";
        setup.Azure.End();
        await setup.PassAsync();

        Assert.AreEqual($"{PlatformRunStatus.Running}|True|True", sentWhileDeploying, "Azure still deploys: the pass reads it again later instead of waiting.");
        var (bundle, tag) = Assert.ContainsSingle(setup.Azure.Sent);
        Assert.AreEqual($"{approvedHash}|{deploying.CreationKey}", $"{bundle.Sha256}|{tag}");
        Assert.AreEqual($"{PlatformRunStatus.Finished}|{PlatformRunCodes.Succeeded}", $"{deploying.Status}|{deploying.Outcome}");
        Assert.AreEqual(PlatformRunCodes.Succeeded, setup.Store.Audit.Single(a => a.Action == AuditEntry.ChangeRequestRunFinished).OutcomeCode);
        Assert.AreEqual($"{ChangeRequestStatus.Verified}|{VerificationStatus.Verified}", $"{setup.Request(requestId).Status}|{Assert.ContainsSingle(setup.Store.Verifications).Status}", "The check after the run ran in the same pass.");
        Assert.Contains(Approver, setup.Actor.ActedAs);
    }

    [TestMethod]
    public async Task TheAuditEntryOfTheStartIsSavedBeforeTheDeploymentIsSent()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        List<string> seen = [];
        setup.Azure.AtSend = _ => seen.Add($"{string.Join(',', setup.Store.Audit.Where(a => a.Action.StartsWith("change_request.run_", StringComparison.Ordinal)).Select(a => a.Action))}:{setup.Request(requestId).Status}");
        await RunAsync(setup, platform, requestId);

        await setup.PassAsync();

        Assert.AreEqual($"{AuditEntry.ChangeRequestRunStarted}:Run", Assert.ContainsSingle(seen));
    }

    [TestMethod]
    public async Task AnIdentityThatCannotSignInRefusesRunAndChangesNothing()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        setup.Azure.SignInFails = true;
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual($"{PlatformRunCodes.IdentityUnavailable}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        AssertNothingRan(setup, requestId, auditBefore);
        Assert.AreEqual(0, platform.Preview.Calls, "Nothing reaches Azure once the identity can't sign in.");
    }

    [TestMethod]
    [DataRow(PlatformRunCodes.AzureRefused, "AuthorizationFailed")]
    [DataRow(PlatformRunCodes.IdentityUnavailable, null)]
    public async Task AzureRefusingTheSendReturnsTheRequestToApprovedSoRunAndMarkAsRunAreOfferedAgain(string failure, string? azureCode)
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        setup.Azure.SendFailure = new ExecutionFailedException(failure, azureCode);

        await setup.PassAsync();

        var run = Assert.ContainsSingle(setup.Store.PlatformRuns);
        var attempt = Assert.ContainsSingle(setup.Request(requestId).Runs);
        Assert.AreEqual($"{PlatformRunStatus.Finished}|{failure}|{azureCode}", $"{run.Status}|{run.Outcome}|{run.AzureErrorCode}");
        Assert.AreEqual($"{ChangeRequestStatus.Approved}|{attempt.Kind}|{attempt.MarkedAtUtc}", $"{setup.Request(requestId).Status}||", "The attempt reads as not run again.");
        Assert.AreEqual(failure, setup.Store.Audit.Single(a => a.Action == AuditEntry.ChangeRequestRunFinished).OutcomeCode);
        Assert.IsEmpty(setup.Store.Verifications, "Nothing changed in Azure, so there is nothing to check.");
        await setup.Runs(new RequestUser(Approver, AppRoles.Approver)).MarkRunAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);
        Assert.AreEqual($"Run|{ChangeRequestRunKind.Manual}|1", $"{setup.Request(requestId).Status}|{attempt.Kind}|{setup.Request(requestId).Runs.Count}");
    }

    [TestMethod]
    public async Task ADeploymentThatFailsInAzureMarksTheRequestFailedWithAzuresCodeSoRetryAndFixApply()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        setup.Azure.End("failed", "QuotaExceeded");
        setup.Reader.Stack = new StackReading("failed", []);

        await setup.PassAsync();

        var run = Assert.ContainsSingle(setup.Store.PlatformRuns);
        Assert.AreEqual($"{PlatformRunCodes.DeploymentFailed}|QuotaExceeded", $"{run.Outcome}|{run.AzureErrorCode}");
        Assert.AreEqual(ChangeRequestStatus.Failed, setup.Request(requestId).Status);
        Assert.AreEqual(PlatformRunCodes.DeploymentFailed, setup.Store.Audit.Single(a => a.Action == AuditEntry.ChangeRequestRunFinished).OutcomeCode);
        var check = Assert.ContainsSingle(setup.Store.Verifications);
        Assert.AreEqual($"{VerificationStatus.CouldNotVerify}|{VerificationFailureCodes.DeploymentFailed}", $"{check.Status}|{check.FailureCode}", "The check shows what the failed deployment left.");
    }

    [TestMethod]
    public async Task AnAzureCodeThatIsTextIsNotStored()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        setup.Azure.End("failed", "The template's password abc is wrong");

        await setup.PassAsync();

        Assert.IsNull(Assert.ContainsSingle(setup.Store.PlatformRuns).AzureErrorCode);
    }

    [TestMethod]
    public async Task ADeploymentAzureStillRunsIsReadAgainOnLaterPassesAndNeverSentTwice()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);

        await setup.PassAsync();
        await setup.PassAsync();
        await setup.PassAsync();

        Assert.ContainsSingle(setup.Azure.Sent);
        Assert.AreEqual(PlatformRunStatus.Running, Assert.ContainsSingle(setup.Store.PlatformRuns).Status);
        Assert.AreEqual(ChangeRequestStatus.Run, setup.Request(requestId).Status);
    }

    [TestMethod]
    public async Task ASendWhoseRecordWasLostIsFoundByItsStackTagAndNotSentAgain()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        var run = Assert.ContainsSingle(setup.Store.PlatformRuns);
        // As if the host stopped after Azure accepted the deployment and before the pass recorded it.
        typeof(PlatformRun).GetProperty(nameof(PlatformRun.DeploymentSentAtUtc))!.SetValue(run, null);

        await setup.PassAsync();
        setup.Azure.End();
        await setup.PassAsync();

        Assert.ContainsSingle(setup.Azure.Sent);
        Assert.AreEqual($"True|{PlatformRunCodes.Succeeded}", $"{run.DeploymentSentAtUtc is not null}|{run.Outcome}");
    }

    [TestMethod]
    public async Task AnUnclearAnswerFromAzureLeavesTheRunOpenForTheNextPass()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        setup.Azure.ReadFailure = new ExecutionFailedException(PlatformRunCodes.AzureUnavailable, "InternalServerError");

        await setup.PassAsync();

        Assert.AreEqual($"{PlatformRunStatus.Running}|", $"{Assert.ContainsSingle(setup.Store.PlatformRuns).Status}|{setup.Store.PlatformRuns[0].Outcome}");
        Assert.AreEqual(ChangeRequestStatus.Run, setup.Request(requestId).Status);
        setup.Azure.ReadFailure = null;
        await setup.PassAsync();
        setup.Azure.End();
        await setup.PassAsync();
        Assert.AreEqual(PlatformRunCodes.Succeeded, setup.Store.PlatformRuns[0].Outcome);
    }

    [TestMethod]
    public async Task AStackSomeoneElseRedeployedLeavesTheResultToTheCheck()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        setup.Azure.Redeploy();

        await setup.PassAsync();

        Assert.AreEqual(PlatformRunCodes.ResultUnknown, Assert.ContainsSingle(setup.Store.PlatformRuns).Outcome);
        Assert.AreEqual($"Verified|{VerificationStatus.Verified}", $"{setup.Request(requestId).Status}|{Assert.ContainsSingle(setup.Store.Verifications).Status}", "The check settled it.");
    }

    [TestMethod]
    public async Task ARunNoPassTookBeforeItExpiredNeverReachedAzureSoTheRequestIsApprovedAgain()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        setup.Time.Advance(PlatformRun.Timeout);

        await setup.PassAsync();

        var run = Assert.ContainsSingle(setup.Store.PlatformRuns);
        Assert.AreEqual($"{PlatformRunStatus.NotFinished}|{PlatformRunCodes.NotStarted}", $"{run.Status}|{run.Outcome}");
        Assert.AreEqual(ChangeRequestStatus.Approved, setup.Request(requestId).Status);
        Assert.IsEmpty(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task ARunTakenAndOpenAtItsExpiryIsNotAFailureItsCheckSettlesIt()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        setup.Time.Advance(PlatformRun.Timeout);

        await setup.PassAsync();

        var run = Assert.ContainsSingle(setup.Store.PlatformRuns);
        Assert.AreEqual($"{PlatformRunStatus.NotFinished}|{PlatformRunCodes.ResultUnknown}", $"{run.Status}|{run.Outcome}");
        Assert.AreEqual($"Verified|{VerificationStatus.Verified}", $"{setup.Request(requestId).Status}|{Assert.ContainsSingle(setup.Store.Verifications).Status}", "Not a failure: the check settled it.");
    }

    [TestMethod]
    public async Task AFinishWhoseCommitAnswerWasLostRecordsTheEndOnce()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        setup.Azure.End();
        setup.Store.LoseNextCommitAnswer = false;
        var results = new PlatformRunResults(setup.Store, setup.Store, setup.Store, setup.PlatformRunQueue, setup.Actor, setup.Events, setup.Time);
        var run = setup.Store.PlatformRuns[0];
        var claimed = new ClaimedPlatformRun(run.Id, requestId, run.Version, run.CreationKey, run.BundleHash, Approver, Deployment: null, DeploymentSent: true, Expired: false);
        setup.Store.LoseNextCommitAnswer = true;

        await results.FinishAsync(claimed, PlatformRunCodes.Succeeded, azureErrorCode: null, CancellationToken.None);

        Assert.ContainsSingle(setup.Store.Audit.Where(a => a.Action == AuditEntry.ChangeRequestRunFinished));
        Assert.ContainsSingle(setup.Store.Verifications);
        Assert.AreEqual(PlatformRunCodes.Succeeded, run.Outcome);
    }

    [TestMethod]
    public async Task VerifyAgainIsRefusedWhileAPlatformRunIsInProgress()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);

        var error = await CodeAsync(() => setup.Runs(new RequestUser(Approver, AppRoles.Approver))
            .VerifyAgainAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None));

        Assert.AreEqual(PlatformRunCodes.RunInProgress, error);
        Assert.IsEmpty(setup.Store.Verifications);
    }

    [TestMethod]
    public async Task RunIsRefusedWhileACheckOfAnEarlierRunIsOpen()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        OpenCheckOf(setup, requestId);
        var auditBefore = setup.Store.Audit.Count;

        Assert.AreEqual(PlatformRunCodes.CheckStillOpen, await CodeAsync(() => RunAsync(setup, platform, requestId)));
        AssertNothingRan(setup, requestId, auditBefore, verifications: 1);
    }

    [TestMethod]
    public async Task ACheckStillOpenWhenTheRunEndsIsReplacedByTheCheckAfterIt()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        var earlier = OpenCheckOf(setup, requestId);
        setup.Azure.End();

        await setup.PassAsync();

        Assert.AreEqual($"{VerificationStatus.NotFinished}|{VerificationNotFinishedReasons.Superseded}", $"{earlier.Status}|{earlier.FailureCode}");
        Assert.AreEqual(VerificationStatus.Verified, setup.Store.Verifications.Single(v => v != earlier).Status);
    }

    [TestMethod]
    public async Task TheSwitchTurnedOffWhileTheWhatIfRunsQueuesNothing()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        platform.Preview.OnCall = () => platform.Settings.Seed(PlatformSettingDefinitions.PlatformExecution.Name, "false", setup.Time.GetUtcNow());
        var auditBefore = setup.Store.Audit.Count;

        Assert.AreEqual(PlatformRunCodes.ExecutionOff, await CodeAsync(() => RunAsync(setup, platform, requestId)));
        Assert.AreEqual(1, platform.Preview.Calls, "The switch was on until the what-if ran.");
        AssertNothingRan(setup, requestId, auditBefore);
    }

    [TestMethod]
    public async Task AnEnvironmentMadeProductionWhileTheWhatIfRunsQueuesNothing()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        platform.Preview.OnCall = () => MakeProductionNow(setup);
        var auditBefore = setup.Store.Audit.Count;

        Assert.AreEqual(ChangeRequestErrorCodes.ApprovalsMissing, await CodeAsync(() => RunAsync(setup, platform, requestId)));
        Assert.AreEqual(1, platform.Preview.Calls);
        AssertNothingRan(setup, requestId, auditBefore);
    }

    [TestMethod]
    public async Task AWhatIfThatWouldDeleteWhatTheBlueprintKeepsRefusesWithItsOwnCode()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        platform.Preview.Failure = new PreviewFailedException(PreviewFailureCodes.DeletesWhatTheBlueprintKeeps, azureErrorCode: null);

        Assert.AreEqual(PlatformRunCodes.DeletesWhatTheBlueprintKeeps, await CodeAsync(() => RunAsync(setup, platform, requestId)));
        Assert.IsEmpty(setup.Store.PlatformRuns);
    }

    [TestMethod]
    public async Task ARepeatedRunWithTheSameKeyAnswersAsQueuedBeforeAnyOtherCheckAndQueuesOnce()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        var request = setup.Request(requestId);
        var command = new RunRequestCommand(Guid.NewGuid(), requestId, request.Version, request.LatestBundleHash!);
        await PlatformRuns(setup, platform, AdminApprover).RunRequestAsync(command, CancellationToken.None);
        // The request is in Run now and the switch is off: a repeat that checked either first would be refused.
        platform.Settings.Seed(PlatformSettingDefinitions.PlatformExecution.Name, "false", setup.Time.GetUtcNow());

        await PlatformRuns(setup, platform, AdminApprover).RunRequestAsync(command, CancellationToken.None);
        await setup.PassAsync();

        Assert.ContainsSingle(setup.Store.PlatformRuns);
        Assert.ContainsSingle(setup.Store.Audit.Where(a => a.Action == AuditEntry.ChangeRequestRunStarted));
        Assert.ContainsSingle(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task AStartWhoseCommitAnswerWasLostQueuesOnce()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        setup.Store.LoseNextCommitAnswer = true;

        await RunAsync(setup, platform, requestId);

        Assert.ContainsSingle(setup.Store.PlatformRuns);
        Assert.ContainsSingle(setup.Request(requestId).Runs);
        Assert.ContainsSingle(setup.Store.Audit.Where(a => a.Action == AuditEntry.ChangeRequestRunStarted));
    }

    [TestMethod]
    public async Task RunAfterARetryRunsTheAttemptTheRetryAdded()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        setup.Azure.End("failed", "Conflict");
        setup.Reader.Stack = new StackReading("failed", []);
        await setup.PassAsync();
        await setup.Runs(new RequestUser(Approver, AppRoles.Approver)).RetryAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);

        await RunAsync(setup, platform, requestId);

        Assert.AreEqual($"2|{ChangeRequestRunKind.Platform}", $"{setup.Store.PlatformRuns[^1].Attempt}|{setup.Request(requestId).Runs.Single(r => r.Attempt == 2).Kind}");
    }

    [TestMethod]
    public async Task AnAdminWhoDidNotApproveTheVersionIsRefusedAndNothingRuns()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(setup, platform, requestId, new RequestUser(SecondApprover, AppRoles.Admin)));

        Assert.AreEqual($"{ChangeRequestErrorCodes.NotAnApprover}|{DomainErrorKind.Forbidden}", $"{error.Code}|{error.Kind}");
        AssertNothingRan(setup, requestId, auditBefore);
    }

    [TestMethod]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Requester)]
    public async Task OnlyAnAdminPressesRunEvenAnApproverOfTheVersion(string role)
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(setup, platform, requestId, new RequestUser(Approver, role)));

        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
        AssertNothingRan(setup, requestId, auditBefore);
    }

    [TestMethod]
    public async Task TheRequesterNeverRunsTheirOwnRequestEvenAsAnAdmin()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId, new RequestUser(Requester, AppRoles.Admin)));

        Assert.AreEqual(ChangeRequestErrorCodes.NotAnApprover, error);
        Assert.IsEmpty(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task RunWithAnotherBundleHashThanTheApprovedOneIsRefused()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        var request = setup.Request(requestId);
        var auditBefore = setup.Store.Audit.Count;

        var error = await CodeAsync(() => PlatformRuns(setup, platform, AdminApprover).RunRequestAsync(
            new RunRequestCommand(Guid.NewGuid(), requestId, request.Version, new string('a', 64)), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.BundleChanged, error);
        AssertNothingRan(setup, requestId, auditBefore);
    }

    [TestMethod]
    public async Task RunWithAStaleExpectedVersionIsAConflict()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        var request = setup.Request(requestId);

        var error = await CodeAsync(() => PlatformRuns(setup, platform, AdminApprover).RunRequestAsync(
            new RunRequestCommand(Guid.NewGuid(), requestId, request.Version - 1, request.LatestBundleHash!), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.VersionConflict, error);
        Assert.IsEmpty(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task OneByteChangedInTheApprovedDeploymentAfterTheApprovalRefusesTheRun()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        var approvedPreview = setup.Store.Runs.Single(r => r.ChangeRequestId == requestId);
        var changed = approvedPreview.Deployment.Replace("Standard_LRS", "Standard_ZRS", StringComparison.Ordinal);
        Assert.AreNotEqual(approvedPreview.Deployment, changed, "The stored deployment holds the value this test changes.");
        typeof(PreviewRun).GetProperty(nameof(PreviewRun.Deployment))!.SetValue(approvedPreview, changed);
        var auditBefore = setup.Store.Audit.Count;

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(PlatformRunCodes.BundleChanged, error);
        AssertNothingRan(setup, requestId, auditBefore);
        Assert.AreEqual(0, platform.Preview.Calls, "Azure is not asked about a bundle that no longer is the approved one.");
    }

    [TestMethod]
    public async Task AVersionApprovedOnceIsNotRunOnceItsEnvironmentIsProduction()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        MakeProductionNow(setup);
        var auditBefore = setup.Store.Audit.Count;

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(ChangeRequestErrorCodes.ApprovalsMissing, error);
        AssertNothingRan(setup, requestId, auditBefore);
        Assert.AreEqual(0, platform.Preview.Calls, "The approvals are counted before Azure is asked.");
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Submitted)]
    [DataRow(ChangeRequestStatus.Rejected)]
    [DataRow(ChangeRequestStatus.Cancelled)]
    [DataRow(ChangeRequestStatus.Draft)]
    public async Task OnlyAnApprovedRequestRunsAndARejectionRunsNothing(ChangeRequestStatus status)
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await setup.SubmittedAsync();
        switch (status)
        {
            case ChangeRequestStatus.Rejected:
                await setup.Approvals(AdminApprover).RejectAsync(
                    new(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, "Use Standard_ZRS."), CancellationToken.None);
                break;
            case ChangeRequestStatus.Cancelled:
                await setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).CancelAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);
                break;
            case ChangeRequestStatus.Draft:
                requestId = await setup.DraftWithVersionAsync(instanceName: "stbilling02");
                break;
        }

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, error);
        Assert.AreEqual(status, setup.Request(requestId).Status);
        Assert.IsEmpty(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task WhileThePlatformExecutionSwitchIsOffNothingRunsAndNothingIsRead()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(executionOn: false);
        var requestId = await ApprovedByAdminAsync(setup);
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual($"{PlatformRunCodes.ExecutionOff}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        AssertNothingRan(setup, requestId, auditBefore);
        Assert.AreEqual(0, platform.Preview.Calls);
    }

    [TestMethod]
    public async Task TurningTheSwitchOffStopsARequestApprovedWhileItWasOn()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        platform.Settings.Seed(PlatformSettingDefinitions.PlatformExecution.Name, "false", setup.Time.GetUtcNow());

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(PlatformRunCodes.ExecutionOff, error);
        Assert.IsEmpty(setup.Azure.Sent);
    }

    [TestMethod]
    public void ANewInstallationStartsWithPlatformExecutionOff() =>
        Assert.IsFalse(PlatformSettingDefinitions.PlatformExecution.Default);

    [TestMethod]
    public async Task AResourceTheApprovedPreviewCreatesThatExistsNowRefusesTheRunWithItsOwnCode()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup, new PreviewChange(StorageId, PreviewChangeKind.Create));
        platform.Preview.Answer = new PreviewResult([new PredictedChange(StorageId, PredictedChangeKind.Modify, UnsupportedReason: null)]);
        var auditBefore = setup.Store.Audit.Count;

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(PlatformRunCodes.ResourceExists, error);
        AssertNothingRan(setup, requestId, auditBefore);
    }

    [TestMethod]
    [DataRow(PredictedChangeKind.Create, StorageId + "2", DisplayName = "Another resource")]
    [DataRow(PredictedChangeKind.Delete, StorageId, DisplayName = "Another change type")]
    public async Task AzureNoLongerMatchingTheApprovedPreviewRefusesTheRun(PredictedChangeKind kind, string resourceId)
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup, new PreviewChange(StorageId, PreviewChangeKind.Modify));
        platform.Preview.Answer = new PreviewResult([new PredictedChange(resourceId, kind, UnsupportedReason: null)]);

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(PlatformRunCodes.AzureChanged, error);
        Assert.IsEmpty(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task TheSameChangesInAnotherOrderAndCaseAndIgnoredResourcesStillMatch()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup, new PreviewChange(StorageId, PreviewChangeKind.Create), new PreviewChange(StorageId + "/blobServices/default", PreviewChangeKind.Create));
        platform.Preview.Answer = new PreviewResult(
        [
            new PredictedChange((StorageId + "/blobServices/default").ToUpperInvariant(), PredictedChangeKind.Create, UnsupportedReason: null),
            new PredictedChange("/subscriptions/x/resourceGroups/rg-billing-dev/providers/Microsoft.Web/sites/other", PredictedChangeKind.Ignore, UnsupportedReason: null),
            new PredictedChange(StorageId, PredictedChangeKind.Create, UnsupportedReason: null),
        ]);

        await RunAsync(setup, platform, requestId);

        Assert.AreEqual(PlatformRunStatus.Queued, Assert.ContainsSingle(setup.Store.PlatformRuns).Status);
    }

    [TestMethod]
    public async Task AWhatIfThatFailsAtRunTimeRefusesTheRunAsCouldNotCheck()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        platform.Preview.Failure = new PreviewFailedException(PreviewFailureCodes.AzureError, "InvalidTemplate");
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(PlatformRunCodes.CouldNotCheck, error.Code);
        Assert.DoesNotContain("InvalidTemplate", error.Message);
        AssertNothingRan(setup, requestId, auditBefore);
    }

    [TestMethod]
    public async Task AnApprovedPreviewThatCountedChangesItDidNotStoreCanNotBeCompared()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup, new PreviewChange(string.Empty, PreviewChangeKind.Create));

        Assert.AreEqual(PlatformRunCodes.CouldNotCheck, await CodeAsync(() => RunAsync(setup, platform, requestId)));
        Assert.IsEmpty(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task APreviewQueuedAfterTheApprovalIsNotTheOneTheRunComparesWith()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        setup.Time.Advance(TimeSpan.FromMinutes(1));
        var later = setup.QueuedPreview(requestId);
        later.Start(later.Version, Guid.NewGuid(), setup.Time.GetUtcNow());
        later.Succeed(later.Version, [], setup.Time.GetUtcNow());

        Assert.AreEqual(PlatformRunCodes.ApprovedPreviewMissing, await CodeAsync(() => RunAsync(setup, platform, requestId)));
        Assert.IsEmpty(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task RunWithoutAVerificationForThisRequestAndBundleIsRefusedBeforeAnythingIsRead()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        var hash = setup.Request(requestId).LatestBundleHash!;
        var approvalProof = new StepUpProof(AppAction.ApproveRequest, StepUpSubject.Approval(requestId, hash), At.AddMinutes(-1), ["pwd", "mfa"]);
        var auditBefore = setup.Store.Audit.Count;

        var missing = await CodeAsync(() => RunWithStepUpAsync(setup, platform, requestId, proof: null));
        var forApproval = await CodeAsync(() => RunWithStepUpAsync(setup, platform, requestId, approvalProof));

        Assert.AreEqual($"{AuthErrorCodes.StepUpRequired}|{AuthErrorCodes.StepUpRequired}", $"{missing}|{forApproval}");
        AssertNothingRan(setup, requestId, auditBefore);
        Assert.AreEqual(0, platform.Settings.Touches);
    }

    [TestMethod]
    public async Task RunVerifiedForThisRequestAndBundleRuns()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        var proof = new StepUpProof(
            AppAction.RunRequest, ChangeRequestPlatformRuns.StepUpFor(new(Guid.Empty, requestId, 0, setup.Request(requestId).LatestBundleHash!)), At.AddMinutes(-1), ["pwd", "mfa"]);

        await RunWithStepUpAsync(setup, platform, requestId, proof);

        Assert.ContainsSingle(setup.Store.PlatformRuns);
    }

    [TestMethod]
    public async Task ThePageOffersRunOnlyToAnAdminWhoApprovedTheVersionWhileTheSwitchIsOn()
    {
        var setup = new Setup();
        var on = new PlatformFakes();
        var off = new PlatformFakes(executionOn: false);
        var requestId = await ApprovedByAdminAsync(setup);

        var approver = await PlatformRuns(setup, on, AdminApprover).GetAccessAsync(requestId, CancellationToken.None);
        var otherAdmin = await PlatformRuns(setup, on, new RequestUser(SecondApprover, AppRoles.Admin)).GetAccessAsync(requestId, CancellationToken.None);
        var switchedOff = await PlatformRuns(setup, off, AdminApprover).GetAccessAsync(requestId, CancellationToken.None);
        var requester = await PlatformRuns(setup, on, new RequestUser(Requester, AppRoles.Requester)).GetAccessAsync(requestId, CancellationToken.None);

        Assert.AreEqual(new PlatformRunAccess(true, true), approver);
        Assert.AreEqual(new PlatformRunAccess(true, false), otherAdmin);
        Assert.AreEqual(new PlatformRunAccess(false, false), switchedOff);
        Assert.AreEqual(new PlatformRunAccess(false, false), requester);
    }

    [TestMethod]
    public async Task ThePageDoesNotOfferRunForAVersionPreviewedAgainAfterItsApprovalAndSaysWhatToDo()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        setup.Time.Advance(TimeSpan.FromMinutes(1));
        var later = setup.QueuedPreview(requestId);
        later.Start(later.Version, Guid.NewGuid(), setup.Time.GetUtcNow());
        later.Succeed(later.Version, [], setup.Time.GetUtcNow());

        var access = await PlatformRuns(setup, platform, AdminApprover).GetAccessAsync(requestId, CancellationToken.None);

        Assert.AreEqual(new PlatformRunAccess(true, false, PlatformRunCodes.ApprovedPreviewMissing), access);
    }

    [TestMethod]
    public async Task EveryReaderOfTheRequestSeesItsPlatformRun()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();

        var requester = await PlatformRuns(setup, platform, new RequestUser(Requester, AppRoles.Requester)).GetAccessAsync(requestId, CancellationToken.None);

        Assert.AreEqual(new PlatformRunDto(1, 1, PlatformRunStatus.Running, DeploymentSent: true, Outcome: null, AzureErrorCode: null), requester.LatestRun);
        Assert.IsFalse(requester.MayRun);
    }

    private static RequestUser AdminApprover => new(Approver, AppRoles.Admin);

    private static async Task<int> ApprovedByAdminAsync(Setup setup, params PreviewChange[] changes)
    {
        var requester = new RequestUser(Requester, AppRoles.Requester);
        var requestId = await setup.DraftWithVersionAsync(requester);
        var preview = setup.QueuedPreview(requestId);
        preview.Start(preview.Version, Guid.NewGuid(), At);
        preview.Succeed(preview.Version, changes, At);
        await setup.Drafts(requester).SubmitAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);
        await setup.ApproveAsync(requestId, AdminApprover);
        return requestId;
    }

    private static Task RunAsync(Setup setup, PlatformFakes platform, int requestId, RequestUser? user = null)
    {
        var request = setup.Request(requestId);
        return PlatformRuns(setup, platform, user ?? AdminApprover).RunRequestAsync(
            new RunRequestCommand(Guid.NewGuid(), requestId, request.Version, request.LatestBundleHash ?? new string('0', 64)), CancellationToken.None);
    }

    private static Task RunWithStepUpAsync(Setup setup, PlatformFakes platform, int requestId, StepUpProof? proof)
    {
        var request = setup.Request(requestId);
        var authorizer = new RoleAuthorizer(AdminApprover);
        var guard = new EntraActionGuard(
            authorizer, AdminApprover, new ListedRoles(), new UserSessions(new NoUsers(), setup.Store, new SessionEndNotifier(NullLogger<SessionEndNotifier>.Instance), setup.Time),
            new EntraCheckSettings(Application: null), new StepUpCheck(new FakeStepUpEvidence(proof), setup.Time), NullLogger<EntraActionGuard>.Instance);
        return PlatformRuns(setup, platform, AdminApprover, guard).RunRequestAsync(
            new RunRequestCommand(Guid.NewGuid(), requestId, request.Version, request.LatestBundleHash!), CancellationToken.None);
    }

    private static ChangeRequestPlatformRuns PlatformRuns(Setup setup, PlatformFakes platform, RequestUser user, IActionGuard? guard = null)
    {
        var checks = new PlatformRunChecks(
            setup.Store, setup.Store, setup.Store, BlueprintFiles.Gate(), new PreviewExecution(BlueprintFiles.Gate(), platform.Preview, setup.Reader),
            FakeSettingStore.Store(platform.Settings, setup.Time), setup.Time);
        var recorder = new PlatformRunRecorder(setup.Store, setup.Store, setup.Store, checks, setup.PlatformRunQueue, setup.Events, setup.Time);
        return new ChangeRequestPlatformRuns(
            guard ?? new TokenRoleGuard(user), new RoleAuthorizer(user), new VisibleScopeResolver(user), user, checks, recorder, setup.Azure);
    }

    /// <summary>A check of the request's latest attempt, waiting: as one queued for an earlier run would be.</summary>
    private static RunVerification OpenCheckOf(Setup setup, int requestId)
    {
        var request = setup.Request(requestId);
        var check = RunVerification.Queue(Guid.NewGuid(), requestId, request.VersionCount, Math.Max(1, request.LatestVersionRuns), request.LatestBundleHash!, Approver, setup.Time.GetUtcNow());
        typeof(RunVerification).GetProperty(nameof(RunVerification.Id))!.SetValue(check, setup.Store.Verifications.Count + 100);
        setup.Store.Verifications.Add(check);
        return check;
    }

    private static void AssertNothingRan(Setup setup, int requestId, int auditBefore, int verifications = 0)
    {
        Assert.IsEmpty(setup.Azure.Sent);
        Assert.IsEmpty(setup.Store.PlatformRuns);
        Assert.AreEqual(ChangeRequestStatus.Approved, setup.Request(requestId).Status);
        Assert.IsEmpty(setup.Request(requestId).Runs.Where(r => r.MarkedAtUtc is not null));
        Assert.HasCount(auditBefore, setup.Store.Audit);
        Assert.HasCount(verifications, setup.Store.Verifications);
        Assert.AreEqual(0, setup.Trigger.Requests, "Nothing was queued for the job.");
    }

    private sealed class PlatformFakes
    {
        public PlatformFakes(bool executionOn = true)
        {
            if (executionOn)
            {
                Settings.Seed(PlatformSettingDefinitions.PlatformExecution.Name, "true", At.AddDays(-1));
            }
        }

        public FakeSettingStore Settings { get; } = new();

        public AnsweringPreviewService Preview { get; } = new();
    }

    private sealed class AnsweringPreviewService : IPreviewService
    {
        public PreviewResult Answer { get; set; } = new([]);

        public PreviewFailedException? Failure { get; set; }

        /// <summary>Runs at each call, while the what-if is out: what changes meanwhile.</summary>
        public Action? OnCall { get; set; }

        public int Calls { get; private set; }

        public Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken)
        {
            Calls++;
            OnCall?.Invoke();
            return Failure is null ? Task.FromResult(Answer) : Task.FromException<PreviewResult>(Failure);
        }
    }
}
