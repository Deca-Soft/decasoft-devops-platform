using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// Verification after a run (DOP-191): Mark as run queues it, the preview job's pass reads Azure through the fake reader and
// records Verified, Failed or could not verify, and Verify again queues another.
public sealed partial class ChangeRequestServiceTests
{
    private const string Storage = "/subscriptions/0000/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/stbilling01";
    private const string Outside = "/subscriptions/0000/resourceGroups/rg/providers/Microsoft.KeyVault/vaults/kv-of-another-team";

    [TestMethod]
    public async Task MarkAsRunQueuesOneVerificationOfThatRun()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();

        await MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        var verification = Assert.ContainsSingle(setup.Store.Verifications);
        Assert.AreEqual(
            $"{requestId}|1|1|{setup.Request(requestId).LatestBundleHash}|{Requester}|{VerificationStatus.Queued}|{At + RunVerification.Timeout}",
            $"{verification.ChangeRequestId}|{verification.VersionNumber}|{verification.Attempt}|{verification.BundleHash}|{verification.RequestedByUserId}|{verification.Status}|{verification.ExpiresAtUtc}");
        Assert.AreEqual(1, setup.Trigger.Requests, "The job is woken once the run committed.");
    }

    [TestMethod]
    public async Task NoAzureCallIsMadeInsideTheMarkAsRunTransaction()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var committed = setup.Store.Commits;

        await MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        Assert.AreEqual(0, setup.Reader.Calls);
        Assert.AreEqual($"{committed + 1}|{VerificationStatus.Queued}", $"{setup.Store.Commits}|{Assert.ContainsSingle(setup.Store.Verifications).Status}");
    }

    [TestMethod]
    public async Task AnEmptyVerificationMarksTheRequestVerifiedForThePersonWhoStartedIt()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.NoChange, [])];

        var pass = await setup.PassAsync();

        Assert.AreEqual($"{ChangeRequestStatus.Verified}|{VerificationStatus.Verified}|1", $"{setup.Request(requestId).Status}|{Latest(setup).Status}|{pass.Verified}");
        var entry = setup.Store.Audit[^1];
        Assert.AreEqual($"{AuditEntry.ChangeRequestVerified}|{Requester}", $"{entry.Action}|{entry.ActorUserId}");
        Assert.AreEqual(Requester, Assert.ContainsSingle(setup.Actor.ActedAs));
    }

    [TestMethod]
    public async Task AVerificationWithDifferencesMarksTheRequestFailed()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.Modify, [new("properties.minimumTlsVersion", PropertyChangeKind.Modify)])];

        await setup.PassAsync();

        Assert.AreEqual($"{ChangeRequestStatus.Failed}|{VerificationStatus.Differences}", $"{setup.Request(requestId).Status}|{Latest(setup).Status}");
        Assert.AreEqual(AuditEntry.ChangeRequestFailed, setup.Store.Audit[^1].Action);
    }

    [TestMethod]
    public async Task AModifyWhoseEveryPropertyChangeHasNoEffectCountsAsNoDifference()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.Modify, [new("properties.encryption.services", PropertyChangeKind.NoEffect)])];

        await setup.PassAsync();

        Assert.AreEqual(ChangeRequestStatus.Verified, setup.Request(requestId).Status);
    }

    [TestMethod]
    public async Task ADeleteIsAlwaysADifference()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.NoChange, []), new(Storage + "-old", PreviewChangeKind.Delete, [])];

        await setup.PassAsync();

        Assert.AreEqual(ChangeRequestStatus.Failed, setup.Request(requestId).Status);
        Assert.AreEqual(PreviewChangeKind.Delete, Assert.ContainsSingle(Latest(setup).Changes).Kind);
    }

    [TestMethod]
    public async Task AnUnsupportedChangeOnATemplateResourceEndsAsCouldNotVerifyNeverVerified()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.Unsupported, [])];

        await setup.PassAsync();

        Assert.AreEqual(
            $"{ChangeRequestStatus.Run}|{VerificationStatus.CouldNotVerify}|{VerificationFailureCodes.NotComparable}",
            $"{setup.Request(requestId).Status}|{Latest(setup).Status}|{Latest(setup).FailureCode}");
    }

    [TestMethod]
    public async Task IgnoreChangesAreStoredAsACountOnlyAndNoIgnoredResourceIdReachesThePage()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.Create, []), new(Outside, PreviewChangeKind.Ignore, []), new(Outside + "2", PreviewChangeKind.Ignore, [])];

        await setup.PassAsync();
        var page = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None);

        var shown = page.LatestVerification!;
        Assert.AreEqual(2, shown.NotComparedCount);
        Assert.AreEqual(Storage, Assert.ContainsSingle(shown.Changes).ResourceId);
        Assert.IsFalse(setup.Store.Verifications.SelectMany(v => v.Changes).Any(c => c.ResourceId.StartsWith(Outside, StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task TheDeploymentsAppliedAndFailedResourcesAreRecordedWithTheVerification()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Reader.Stack = new("failed", [new(Storage, StackResourceState.Applied, null), new(Storage + "/blobServices/default", StackResourceState.Failed, "Conflict")]);

        await setup.PassAsync();
        var shown = (await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None)).LatestVerification!;

        Assert.AreEqual($"True|failed|1|1", $"{shown.StackFound}|{shown.StackProvisioningState}|{shown.AppliedCount}|{shown.FailedCount}");
        Assert.AreEqual(
            $"{Storage}/blobServices/default Failed Conflict;{Storage} Applied ",
            string.Join(';', shown.StackResources.Select(r => $"{r.ResourceId} {r.State} {r.ErrorCode}")));
    }

    [TestMethod]
    public async Task AVerificationAzureRefusedLeavesTheRequestInRunWithAStableCode()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Reader.Failure = new VerificationFailedException(VerificationFailureCodes.AzureError, "AuthorizationFailed");

        await setup.PassAsync();

        var verification = Latest(setup);
        Assert.AreEqual(
            $"{ChangeRequestStatus.Run}|{VerificationStatus.CouldNotVerify}|{VerificationFailureCodes.AzureError}|AuthorizationFailed",
            $"{setup.Request(requestId).Status}|{verification.Status}|{verification.FailureCode}|{verification.AzureErrorCode}");
        Assert.AreEqual(AuditEntry.ChangeRequestMarkedRun, setup.Store.Audit[^1].Action, "Nothing was recorded on the request.");
    }

    [TestMethod]
    public async Task AVerificationStoppedByAShutdownStaysNotFinishedAndRunsAgain()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Reader.Held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stopping = new CancellationTokenSource();

        var pass = setup.PassAsync(stopping.Token);
        await setup.Reader.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await stopping.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pass);
        var stopped = Latest(setup);
        Assert.AreEqual($"{VerificationStatus.Running}||{ChangeRequestStatus.Run}", $"{stopped.Status}|{stopped.FailureCode}|{setup.Request(requestId).Status}");

        setup.Reader.Held = null;
        await setup.PassAsync();

        Assert.AreEqual($"{VerificationStatus.Verified}|{ChangeRequestStatus.Verified}", $"{Latest(setup).Status}|{setup.Request(requestId).Status}");
    }

    [TestMethod]
    public async Task AVerificationNoPassFinishedByItsExpiryIsNotFinishedAndLeavesTheRequestInRun()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Time.Advance(RunVerification.Timeout);

        await setup.PassAsync();

        Assert.AreEqual(
            $"{VerificationStatus.NotFinished}|{VerificationNotFinishedReasons.NotStarted}|{ChangeRequestStatus.Run}|0",
            $"{Latest(setup).Status}|{Latest(setup).FailureCode}|{setup.Request(requestId).Status}|{setup.Reader.Calls}");
    }

    [TestMethod]
    public async Task TheTemplateHashShowsAsNotCheckedWithAStableCode()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);

        await setup.PassAsync();
        var shown = (await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None)).LatestVerification!;

        Assert.AreEqual(TemplateHashChecks.NotChecked, shown.TemplateHashCheck);
    }

    [TestMethod]
    public async Task RecordingAResultWhoseCommitAnswerWasLostLeavesOneStatusChangeAndOneAuditEntry()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        var auditBefore = setup.Store.Audit.Count;
        setup.Store.LoseNextCommitAnswer = true;

        await setup.PassAsync();

        Assert.AreEqual(ChangeRequestStatus.Verified, setup.Request(requestId).Status);
        Assert.AreEqual(AuditEntry.ChangeRequestVerified, Assert.ContainsSingle(setup.Store.Audit.Skip(auditBefore)).Action);
    }

    [TestMethod]
    public async Task ALateResultOfAVerificationAlreadyFinishedChangesNothing()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        await setup.PassAsync();
        var finished = Latest(setup);
        var auditBefore = setup.Store.Audit.Count;

        await setup.Results.RecordAsync(finished.Id, finished.Version - 1, new([new(Storage, PreviewChangeKind.Create, [])], Stack: null), CancellationToken.None);
        await setup.Results.FailAsync(finished.Id, finished.Version - 1, VerificationFailureCodes.AzureError, azureErrorCode: null, CancellationToken.None);

        Assert.AreEqual($"{VerificationStatus.Verified}|{ChangeRequestStatus.Verified}", $"{finished.Status}|{setup.Request(requestId).Status}");
        Assert.HasCount(auditBefore, setup.Store.Audit);
    }

    [TestMethod]
    public async Task VerifyAgainOnARequestInRunQueuesANewVerification()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Reader.Failure = new VerificationFailedException(VerificationFailureCodes.IdentityUnavailable);
        await setup.PassAsync();

        await VerifyAgainAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        Assert.AreEqual($"{VerificationStatus.CouldNotVerify} {VerificationStatus.Queued}", string.Join(' ', setup.Store.Verifications.Select(v => v.Status)));
        Assert.AreEqual(AuditEntry.ChangeRequestVerificationQueued, setup.Store.Audit[^1].Action);
    }

    [TestMethod]
    public async Task VerifyAgainOnAFailedRequestQueuesANewVerificationAndChangesNoStatusNorCallsAzure()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        var version = setup.Request(requestId).Version;
        var calls = setup.Reader.Calls;

        await VerifyAgainAsync(setup, requestId, new RequestUser(Approver, AppRoles.Approver));

        Assert.AreEqual(
            $"{ChangeRequestStatus.Failed}|{version}|{calls}|{VerificationStatus.Queued}|{Approver}",
            $"{setup.Request(requestId).Status}|{setup.Request(requestId).Version}|{setup.Reader.Calls}|{Latest(setup).Status}|{Latest(setup).RequestedByUserId}");
    }

    [TestMethod]
    public async Task VerifyAgainOnAFailedRequestWithAnEmptyVerificationMarksItVerified()
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);
        await VerifyAgainAsync(setup, requestId, new RequestUser(Approver, AppRoles.Approver));
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.NoChange, [])];

        await setup.PassAsync();

        Assert.AreEqual(ChangeRequestStatus.Verified, setup.Request(requestId).Status);
        Assert.AreEqual($"{AuditEntry.ChangeRequestVerified}|{Approver}", $"{setup.Store.Audit[^1].Action}|{setup.Store.Audit[^1].ActorUserId}");
    }

    [TestMethod]
    public async Task VerifyAgainWhileAVerificationWaitsQueuesNoSecondOne()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        var auditBefore = setup.Store.Audit.Count;

        await VerifyAgainAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        Assert.ContainsSingle(setup.Store.Verifications);
        Assert.HasCount(auditBefore, setup.Store.Audit);
    }

    [TestMethod]
    public async Task VerifyAgainAfterTheWaitingVerificationExpiredQueuesANewOne()
    {
        var setup = new Setup();
        var requestId = await RunAsync(setup);
        setup.Time.Advance(RunVerification.Timeout);

        await VerifyAgainAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));

        Assert.AreEqual($"{VerificationStatus.NotFinished} {VerificationStatus.Queued}", string.Join(' ', setup.Store.Verifications.Select(v => v.Status)));
    }

    [TestMethod]
    [DataRow(OtherMember, AppRoles.Viewer)]
    [DataRow(OtherMember, AppRoles.Requester)]
    public async Task VerifyAgainByAViewerOrByARequesterWhoDidNotMakeTheRequestIsRefused(int userId, string role)
    {
        var setup = new Setup();
        var requestId = await FailedAsync(setup);

        var error = await CodeAsync(() => VerifyAgainAsync(setup, requestId, new RequestUser(userId, role)));

        Assert.AreEqual(AuthErrorCodes.Forbidden, error);
        Assert.HasCount(1, setup.Store.Verifications);
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Approved)]
    [DataRow(ChangeRequestStatus.Verified)]
    public async Task VerifyAgainOnARequestNeitherRunNorFailedIsRefused(ChangeRequestStatus status)
    {
        var setup = new Setup();
        int requestId;
        if (status == ChangeRequestStatus.Approved)
        {
            requestId = await setup.ApprovedAsync();
        }
        else
        {
            requestId = await RunAsync(setup);
            await setup.PassAsync();
        }

        var error = await CodeAsync(() => VerifyAgainAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester)));

        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, error);
    }

    private static async Task<int> RunAsync(Setup setup)
    {
        var requestId = await setup.ApprovedAsync();
        await MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));
        return requestId;
    }

    private static async Task<int> FailedAsync(Setup setup)
    {
        var requestId = await RunAsync(setup);
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.Create, [])];
        await setup.PassAsync();
        Assert.AreEqual(ChangeRequestStatus.Failed, setup.Request(requestId).Status, "Arranged: the first verification found a difference.");
        return requestId;
    }

    private static Task<bool> VerifyAgainAsync(Setup setup, int requestId, RequestUser user) =>
        setup.Runs(user).VerifyAgainAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);

    private static RunVerification Latest(Setup setup) => setup.Store.Verifications[^1];
}
