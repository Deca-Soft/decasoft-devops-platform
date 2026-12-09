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
    public async Task RunByAnAdminWhoApprovedTheVersionDeploysTheApprovedBundleOnceAndQueuesItsVerification()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        var approvedHash = setup.Request(requestId).LatestBundleHash;

        var outcome = await RunAsync(setup, platform, requestId);

        var run = Assert.ContainsSingle(setup.Request(requestId).Runs);
        Assert.AreEqual(PlatformRunOutcome.Succeeded, outcome);
        Assert.AreEqual($"Run|{ChangeRequestRunKind.Platform}|{Approver}", $"{setup.Request(requestId).Status}|{run.Kind}|{run.MarkedByUserId}");
        Assert.AreEqual(approvedHash, Assert.ContainsSingle(platform.Executor.Deployed).Sha256);
        Assert.AreEqual(PlatformRunCodes.Succeeded, setup.Store.Audit.Single(a => a.Action == AuditEntry.ChangeRequestRunFinished).OutcomeCode);
        Assert.AreEqual($"{VerificationStatus.Queued}|1", $"{Assert.ContainsSingle(setup.Store.Verifications).Status}|{setup.Trigger.Requests}");
    }

    [TestMethod]
    public async Task TheAuditEntryOfTheRunIsSavedBeforeTheDeploymentIsCalled()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);

        await RunAsync(setup, platform, requestId);

        Assert.AreEqual($"{AuditEntry.ChangeRequestRunStarted}:Run", Assert.ContainsSingle(platform.Executor.SeenAtCall));
    }

    [TestMethod]
    public async Task AnAdminWhoDidNotApproveTheVersionIsRefusedAndNothingRuns()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(setup, platform, requestId, new RequestUser(SecondApprover, AppRoles.Admin)));

        Assert.AreEqual($"{ChangeRequestErrorCodes.NotAnApprover}|{DomainErrorKind.Forbidden}", $"{error.Code}|{error.Kind}");
        AssertNothingRan(setup, platform, requestId, auditBefore);
    }

    [TestMethod]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Requester)]
    public async Task OnlyAnAdminPressesRunEvenAnApproverOfTheVersion(string role)
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(setup, platform, requestId, new RequestUser(Approver, role)));

        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
        AssertNothingRan(setup, platform, requestId, auditBefore);
    }

    [TestMethod]
    public async Task TheRequesterNeverRunsTheirOwnRequestEvenAsAnAdmin()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId, new RequestUser(Requester, AppRoles.Admin)));

        Assert.AreEqual(ChangeRequestErrorCodes.NotAnApprover, error);
        Assert.IsEmpty(platform.Executor.Deployed);
    }

    [TestMethod]
    public async Task RunWithAnotherBundleHashThanTheApprovedOneIsRefused()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        var request = setup.Request(requestId);
        var auditBefore = setup.Store.Audit.Count;

        var error = await CodeAsync(() => PlatformRuns(setup, platform, AdminApprover).RunRequestAsync(
            new RunRequestCommand(Guid.NewGuid(), requestId, request.Version, new string('a', 64)), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.BundleChanged, error);
        AssertNothingRan(setup, platform, requestId, auditBefore);
    }

    [TestMethod]
    public async Task RunWithAStaleExpectedVersionIsAConflict()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        var request = setup.Request(requestId);

        var error = await CodeAsync(() => PlatformRuns(setup, platform, AdminApprover).RunRequestAsync(
            new RunRequestCommand(Guid.NewGuid(), requestId, request.Version - 1, request.LatestBundleHash!), CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.VersionConflict, error);
        Assert.IsEmpty(platform.Executor.Deployed);
    }

    [TestMethod]
    public async Task OneByteChangedInTheApprovedDeploymentAfterTheApprovalRefusesTheRun()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        var approvedPreview = setup.Store.Runs.Single(r => r.ChangeRequestId == requestId);
        var changed = approvedPreview.Deployment.Replace("Standard_LRS", "Standard_ZRS", StringComparison.Ordinal);
        Assert.AreNotEqual(approvedPreview.Deployment, changed, "The stored deployment holds the value this test changes.");
        typeof(PreviewRun).GetProperty(nameof(PreviewRun.Deployment))!.SetValue(approvedPreview, changed);
        var auditBefore = setup.Store.Audit.Count;

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(PlatformRunCodes.BundleChanged, error);
        AssertNothingRan(setup, platform, requestId, auditBefore);
        Assert.AreEqual(0, platform.Preview.Calls, "Azure is not asked about a bundle that no longer is the approved one.");
    }

    [TestMethod]
    public async Task AVersionApprovedOnceIsNotRunOnceItsEnvironmentIsProduction()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        MakeProductionNow(setup);
        var auditBefore = setup.Store.Audit.Count;

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(ChangeRequestErrorCodes.ApprovalsMissing, error);
        AssertNothingRan(setup, platform, requestId, auditBefore);
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Submitted)]
    [DataRow(ChangeRequestStatus.Rejected)]
    [DataRow(ChangeRequestStatus.Cancelled)]
    [DataRow(ChangeRequestStatus.Draft)]
    public async Task OnlyAnApprovedRequestRunsAndARejectionRunsNothing(ChangeRequestStatus status)
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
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
        Assert.IsEmpty(platform.Executor.Deployed);
    }

    [TestMethod]
    public async Task WhileThePlatformExecutionSwitchIsOffNothingRunsAndNothingIsRead()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup, executionOn: false);
        var requestId = await ApprovedByAdminAsync(setup);
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual($"{PlatformRunCodes.ExecutionOff}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        AssertNothingRan(setup, platform, requestId, auditBefore);
        Assert.AreEqual(0, platform.Preview.Calls);
    }

    [TestMethod]
    public async Task TurningTheSwitchOffStopsARequestApprovedWhileItWasOn()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        platform.Settings.Seed(PlatformSettingDefinitions.PlatformExecution.Name, "false", setup.Time.GetUtcNow());

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(PlatformRunCodes.ExecutionOff, error);
        Assert.IsEmpty(platform.Executor.Deployed);
    }

    [TestMethod]
    public void ANewInstallationStartsWithPlatformExecutionOff() =>
        Assert.IsFalse(PlatformSettingDefinitions.PlatformExecution.Default);

    [TestMethod]
    public async Task AResourceTheApprovedPreviewCreatesThatExistsNowRefusesTheRunWithItsOwnCode()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup, new PreviewChange(StorageId, PreviewChangeKind.Create));
        platform.Preview.Answer = new PreviewResult([new PredictedChange(StorageId, PredictedChangeKind.Modify, UnsupportedReason: null)]);
        var auditBefore = setup.Store.Audit.Count;

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(PlatformRunCodes.ResourceExists, error);
        AssertNothingRan(setup, platform, requestId, auditBefore);
    }

    [TestMethod]
    [DataRow(PredictedChangeKind.Create, StorageId + "2", DisplayName = "Another resource")]
    [DataRow(PredictedChangeKind.Delete, StorageId, DisplayName = "Another change type")]
    public async Task AzureNoLongerMatchingTheApprovedPreviewRefusesTheRun(PredictedChangeKind kind, string resourceId)
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup, new PreviewChange(StorageId, PreviewChangeKind.Modify));
        platform.Preview.Answer = new PreviewResult([new PredictedChange(resourceId, kind, UnsupportedReason: null)]);

        var error = await CodeAsync(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(PlatformRunCodes.AzureChanged, error);
        Assert.IsEmpty(platform.Executor.Deployed);
    }

    [TestMethod]
    public async Task TheSameChangesInAnotherOrderAndCaseAndIgnoredResourcesStillMatch()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup, new PreviewChange(StorageId, PreviewChangeKind.Create), new PreviewChange(StorageId + "/blobServices/default", PreviewChangeKind.Create));
        platform.Preview.Answer = new PreviewResult(
        [
            new PredictedChange((StorageId + "/blobServices/default").ToUpperInvariant(), PredictedChangeKind.Create, UnsupportedReason: null),
            new PredictedChange("/subscriptions/x/resourceGroups/rg-billing-dev/providers/Microsoft.Web/sites/other", PredictedChangeKind.Ignore, UnsupportedReason: null),
            new PredictedChange(StorageId, PredictedChangeKind.Create, UnsupportedReason: null),
        ]);

        Assert.AreEqual(PlatformRunOutcome.Succeeded, await RunAsync(setup, platform, requestId));
    }

    [TestMethod]
    public async Task AWhatIfThatFailsAtRunTimeRefusesTheRunAsCouldNotCheck()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        platform.Preview.Failure = new PreviewFailedException(PreviewFailureCodes.AzureError, "InvalidTemplate");
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(PlatformRunCodes.CouldNotCheck, error.Code);
        Assert.DoesNotContain("InvalidTemplate", error.Message);
        AssertNothingRan(setup, platform, requestId, auditBefore);
    }

    [TestMethod]
    public async Task AnApprovedPreviewThatCountedChangesItDidNotStoreCanNotBeCompared()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup, new PreviewChange(string.Empty, PreviewChangeKind.Create));

        Assert.AreEqual(PlatformRunCodes.CouldNotCheck, await CodeAsync(() => RunAsync(setup, platform, requestId)));
        Assert.IsEmpty(platform.Executor.Deployed);
    }

    [TestMethod]
    public async Task APreviewQueuedAfterTheApprovalIsNotTheOneTheRunComparesWith()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        setup.Time.Advance(TimeSpan.FromMinutes(1));
        var later = setup.QueuedPreview(requestId);
        later.Start(later.Version, Guid.NewGuid(), setup.Time.GetUtcNow());
        later.Succeed(later.Version, [], setup.Time.GetUtcNow());

        Assert.AreEqual(PlatformRunCodes.ApprovedPreviewMissing, await CodeAsync(() => RunAsync(setup, platform, requestId)));
        Assert.IsEmpty(platform.Executor.Deployed);
    }

    [TestMethod]
    public async Task RunWithoutAVerificationForThisRequestAndBundleIsRefusedBeforeAnythingIsRead()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        var hash = setup.Request(requestId).LatestBundleHash!;
        var approvalProof = new StepUpProof(AppAction.ApproveRequest, StepUpSubject.Approval(requestId, hash), At.AddMinutes(-1), ["pwd", "mfa"]);
        var auditBefore = setup.Store.Audit.Count;

        var missing = await CodeAsync(() => RunWithStepUpAsync(setup, platform, requestId, proof: null));
        var forApproval = await CodeAsync(() => RunWithStepUpAsync(setup, platform, requestId, approvalProof));

        Assert.AreEqual($"{AuthErrorCodes.StepUpRequired}|{AuthErrorCodes.StepUpRequired}", $"{missing}|{forApproval}");
        AssertNothingRan(setup, platform, requestId, auditBefore);
        Assert.AreEqual(0, platform.Settings.Touches);
    }

    [TestMethod]
    public async Task RunVerifiedForThisRequestAndBundleRuns()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        var proof = new StepUpProof(
            AppAction.RunRequest, ChangeRequestPlatformRuns.StepUpFor(new(Guid.Empty, requestId, 0, setup.Request(requestId).LatestBundleHash!)), At.AddMinutes(-1), ["pwd", "mfa"]);

        Assert.AreEqual(PlatformRunOutcome.Succeeded, await RunWithStepUpAsync(setup, platform, requestId, proof));
    }

    [TestMethod]
    public async Task ADeploymentAzureFailsIsRecordedWithItsCodeAndStillVerified()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        platform.Executor.Failure = new ExecutionFailedException(PlatformRunCodes.DeploymentFailed, "QuotaExceeded");

        var outcome = await RunAsync(setup, platform, requestId);

        Assert.AreEqual(PlatformRunOutcome.Failed, outcome);
        Assert.AreEqual(PlatformRunCodes.DeploymentFailed, setup.Store.Audit.Single(a => a.Action == AuditEntry.ChangeRequestRunFinished).OutcomeCode);
        Assert.AreEqual($"Run|{VerificationStatus.Queued}", $"{setup.Request(requestId).Status}|{Assert.ContainsSingle(setup.Store.Verifications).Status}");
    }

    [TestMethod]
    public async Task ARepeatedRunWithTheSameKeyDeploysOnce()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        var request = setup.Request(requestId);
        var command = new RunRequestCommand(Guid.NewGuid(), requestId, request.Version, request.LatestBundleHash!);
        await PlatformRuns(setup, platform, AdminApprover).RunRequestAsync(command, CancellationToken.None);

        var error = await CodeAsync(() => PlatformRuns(setup, platform, AdminApprover).RunRequestAsync(command, CancellationToken.None));

        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, error);
        Assert.ContainsSingle(platform.Executor.Deployed);
        Assert.ContainsSingle(setup.Store.Audit.Where(a => a.Action == AuditEntry.ChangeRequestRunStarted));
    }

    [TestMethod]
    public async Task AStartWhoseCommitAnswerWasLostDeploysOnce()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        setup.Store.LoseNextCommitAnswer = true;

        Assert.AreEqual(PlatformRunOutcome.Succeeded, await RunAsync(setup, platform, requestId));
        Assert.ContainsSingle(platform.Executor.Deployed);
        Assert.ContainsSingle(setup.Request(requestId).Runs);
    }

    [TestMethod]
    public async Task ARunCancelledWhileAzureDeploysStaysStartedAndNotFinished()
    {
        var setup = new Setup();
        var platform = new PlatformFakes(setup);
        var requestId = await ApprovedByAdminAsync(setup);
        platform.Executor.Failure = new OperationCanceledException();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => RunAsync(setup, platform, requestId));

        Assert.AreEqual(ChangeRequestStatus.Run, setup.Request(requestId).Status);
        Assert.IsEmpty(setup.Store.Audit.Where(a => a.Action == AuditEntry.ChangeRequestRunFinished));
        Assert.IsEmpty(setup.Store.Verifications);
    }

    [TestMethod]
    public async Task ThePageOffersRunOnlyToAnAdminWhoApprovedTheVersionWhileTheSwitchIsOn()
    {
        var setup = new Setup();
        var on = new PlatformFakes(setup);
        var off = new PlatformFakes(setup, executionOn: false);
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

    private static Task<PlatformRunOutcome> RunAsync(Setup setup, PlatformFakes platform, int requestId, RequestUser? user = null)
    {
        var request = setup.Request(requestId);
        return PlatformRuns(setup, platform, user ?? AdminApprover).RunRequestAsync(
            new RunRequestCommand(Guid.NewGuid(), requestId, request.Version, request.LatestBundleHash ?? new string('0', 64)), CancellationToken.None);
    }

    private static Task<PlatformRunOutcome> RunWithStepUpAsync(Setup setup, PlatformFakes platform, int requestId, StepUpProof? proof)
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
            setup.Store, setup.Store, BlueprintFiles.Gate(), new PreviewExecution(BlueprintFiles.Gate(), platform.Preview, setup.Reader),
            FakeSettingStore.Store(platform.Settings, setup.Time), setup.Time);
        var recorder = new PlatformRunRecorder(setup.Store, setup.Store, setup.Store, setup.Store, new VerificationQueuing(setup.Store, setup.Trigger, setup.Time), setup.Events, setup.Time);
        return new ChangeRequestPlatformRuns(
            guard ?? new TokenRoleGuard(user), new RoleAuthorizer(user), new VisibleScopeResolver(user), user, checks, recorder, platform.Executor);
    }

    private static void AssertNothingRan(Setup setup, PlatformFakes platform, int requestId, int auditBefore)
    {
        Assert.IsEmpty(platform.Executor.Deployed);
        Assert.AreEqual(ChangeRequestStatus.Approved, setup.Request(requestId).Status);
        Assert.IsEmpty(setup.Request(requestId).Runs);
        Assert.HasCount(auditBefore, setup.Store.Audit);
    }

    private sealed class PlatformFakes
    {
        public PlatformFakes(Setup setup, bool executionOn = true)
        {
            if (executionOn)
            {
                Settings.Seed(PlatformSettingDefinitions.PlatformExecution.Name, "true", At.AddDays(-1));
            }

            Executor = new RecordingExecutor(setup);
        }

        public FakeSettingStore Settings { get; } = new();

        public AnsweringPreviewService Preview { get; } = new();

        public RecordingExecutor Executor { get; }
    }

    private sealed class AnsweringPreviewService : IPreviewService
    {
        public PreviewResult Answer { get; set; } = new([]);

        public PreviewFailedException? Failure { get; set; }

        public int Calls { get; private set; }

        public Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken)
        {
            Calls++;
            return Failure is null ? Task.FromResult(Answer) : Task.FromException<PreviewResult>(Failure);
        }
    }

    /// <summary>Records each bundle deployed, and the run's audit entries and the request's status as they were at the call.</summary>
    private sealed class RecordingExecutor(Setup setup) : IDeploymentExecutor
    {
        public List<ApprovalBundle> Deployed { get; } = [];

        public List<string> SeenAtCall { get; } = [];

        public Exception? Failure { get; set; }

        public Task DeployAsync(ApprovalBundle bundle, CancellationToken cancellationToken)
        {
            Deployed.Add(bundle);
            var request = setup.Store.Requests.Single(r => r.StackName == bundle.StackName.Value);
            SeenAtCall.Add($"{string.Join(',', setup.Store.Audit.Where(a => a.Action.StartsWith("change_request.run_", StringComparison.Ordinal)).Select(a => a.Action))}:{request.Status}");
            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }
    }
}
