using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// DOP-170: once a deployment may have reached Azure, the run never ends as "nothing reached Azure"; before the send, a
// refusal ends it at once; the open page hears each step; and Verify again follows the rule the page shows.
public sealed partial class ChangeRequestServiceTests
{
    [TestMethod]
    [DataRow(PlatformRunCodes.IdentityUnavailable, null)]
    [DataRow(PlatformRunCodes.AzureRefused, "AuthorizationFailed")]
    public async Task AReadThatFailsAfterTheSendKeepsFollowingTheRunAndNeverApprovesTheRequestAgain(string failure, string? azureCode)
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        setup.Azure.ReadFailure = new ExecutionFailedException(failure, azureCode);

        await setup.PassAsync();

        var run = Assert.ContainsSingle(setup.Store.PlatformRuns);
        Assert.AreEqual($"{PlatformRunStatus.Running}|", $"{run.Status}|{run.Outcome}", "Azure holds the deployment: the run is still followed.");
        Assert.AreEqual(ChangeRequestStatus.Run, setup.Request(requestId).Status);
        Assert.IsEmpty(setup.Store.Audit.Where(a => a.Action == AuditEntry.ChangeRequestRunFinished));
        setup.Azure.ReadFailure = null;
        setup.Azure.End();
        await setup.PassAsync();
        Assert.AreEqual(PlatformRunCodes.Succeeded, run.Outcome);
        Assert.ContainsSingle(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task ADeploymentThatNoLongerRebuildsToItsHashAfterTheSendIsStillFollowed()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        // As a platform release that changes what the stored deployment rebuilds to, while Azure deploys the approved one.
        var approvedPreview = setup.Store.Runs.Single(r => r.ChangeRequestId == requestId);
        typeof(PreviewRun).GetProperty(nameof(PreviewRun.Deployment))!.SetValue(approvedPreview, approvedPreview.Deployment.Replace("Standard_LRS", "Standard_ZRS", StringComparison.Ordinal));

        await setup.PassAsync();

        var run = Assert.ContainsSingle(setup.Store.PlatformRuns);
        Assert.AreEqual($"{PlatformRunStatus.Running}|", $"{run.Status}|{run.Outcome}");
        Assert.AreEqual(ChangeRequestStatus.Run, setup.Request(requestId).Status);
        setup.Azure.End();
        await setup.PassAsync();
        Assert.AreEqual(PlatformRunCodes.Succeeded, run.Outcome);
    }

    [TestMethod]
    public async Task ASendTheHostStoppedBeforeRecordingIsFollowedEvenWhenTheDeploymentNoLongerRebuildsToItsHash()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        var run = Assert.ContainsSingle(setup.Store.PlatformRuns);
        // As a host stopped after Azure took the send and before the sent mark committed, which it then never writes.
        typeof(PlatformRun).GetProperty(nameof(PlatformRun.DeploymentSentAtUtc))!.SetValue(run, null);
        // As the release that stopped the host, which changes what the stored deployment rebuilds to.
        var approvedPreview = setup.Store.Runs.Single(r => r.ChangeRequestId == requestId);
        typeof(PreviewRun).GetProperty(nameof(PreviewRun.Deployment))!.SetValue(approvedPreview, approvedPreview.Deployment.Replace("Standard_LRS", "Standard_ZRS", StringComparison.Ordinal));

        await setup.PassAsync();

        Assert.AreEqual($"{PlatformRunStatus.Running}|True|", $"{run.Status}|{run.DeploymentSentAtUtc is not null}|{run.Outcome}", "The stack's tag shows the send reached Azure.");
        Assert.AreEqual(ChangeRequestStatus.Run, setup.Request(requestId).Status);
        setup.Azure.End();
        await setup.PassAsync();
        Assert.AreEqual(PlatformRunCodes.Succeeded, run.Outcome);
        Assert.ContainsSingle(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task AReadThatThrowsRightAfterASuccessfulSendStillRecordsTheSend()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        // As Azure.Core's network timeout, which no token of the host cancelled.
        setup.Azure.AtSend = _ => setup.Azure.ReadFailure = new TaskCanceledException();

        await setup.PassAsync();

        var run = Assert.ContainsSingle(setup.Store.PlatformRuns);
        Assert.AreEqual($"{PlatformRunStatus.Running}|True|", $"{run.Status}|{run.DeploymentSentAtUtc is not null}|{run.Outcome}");
        Assert.AreEqual(ChangeRequestStatus.Run, setup.Request(requestId).Status);
    }

    [TestMethod]
    public async Task ASendThatFailsAfterAzureTookItIsFollowedAsSentNotReturnedToApproved()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        setup.Azure.SendFailure = new ExecutionFailedException(PlatformRunCodes.AzureRefused, "DeploymentStackInNonTerminalState");
        setup.Azure.SendFailureAfterAccepting = true;

        await setup.PassAsync();

        var run = Assert.ContainsSingle(setup.Store.PlatformRuns);
        Assert.AreEqual($"{PlatformRunStatus.Running}|True|", $"{run.Status}|{run.DeploymentSentAtUtc is not null}|{run.Outcome}", "The stack's tag shows the send reached Azure.");
        Assert.AreEqual(ChangeRequestStatus.Run, setup.Request(requestId).Status);
        setup.Azure.End();
        await setup.PassAsync();
        Assert.AreEqual(PlatformRunCodes.Succeeded, run.Outcome);
        Assert.ContainsSingle(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task AnEndThatSaysNothingReachedAzureIsRecordedAsUnknownOnceTheSendWasRecorded()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        var run = setup.Store.PlatformRuns[0];
        var claimed = new ClaimedPlatformRun(run.Id, requestId, run.Version, run.CreationKey, run.BundleHash, Approver, Deployment: null, DeploymentSent: true, Expired: false);
        var results = new PlatformRunResults(setup.Store, setup.Store, setup.Store, setup.PlatformRunQueue, setup.Actor, setup.Events, setup.Time);

        await results.FinishAsync(claimed, PlatformRunCodes.IdentityUnavailable, azureErrorCode: null, CancellationToken.None);

        Assert.AreEqual(PlatformRunCodes.ResultUnknown, run.Outcome);
        Assert.AreEqual(ChangeRequestStatus.Run, setup.Request(requestId).Status, "A deployment Azure took is never read as nothing reached Azure.");
        Assert.ContainsSingle(setup.Store.Verifications);
    }

    [TestMethod]
    public async Task AMissingRoleOnTheReadBeforeTheSendEndsTheRunAsRefusedInOnePass()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        setup.Azure.ReadFailure = new ExecutionFailedException(PlatformRunCodes.AzureRefused, "AuthorizationFailed");

        await setup.PassAsync();

        var run = Assert.ContainsSingle(setup.Store.PlatformRuns);
        Assert.AreEqual($"{PlatformRunStatus.Finished}|{PlatformRunCodes.AzureRefused}|AuthorizationFailed", $"{run.Status}|{run.Outcome}|{run.AzureErrorCode}");
        Assert.AreEqual(ChangeRequestStatus.Approved, setup.Request(requestId).Status);
        Assert.IsEmpty(setup.Azure.Sent);
    }

    [TestMethod]
    public async Task TheOpenPageHearsWhenTheJobTakesTheRunAndWhenAzureTakesTheDeployment()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        setup.Published.Clear();
        (int Heard, PlatformRunDto? Read) atSend = default;
        setup.Azure.AtSend = _ => atSend = (Heard(), setup.PlatformRunQueue.ReadLatestAsync(requestId, CancellationToken.None).Result);

        await setup.PassAsync();

        Assert.AreEqual(1, atSend.Heard, "Taking the run is pushed before Azure is called.");
        Assert.AreEqual($"{PlatformRunStatus.Running}|False", $"{atSend.Read?.Status}|{atSend.Read?.DeploymentSent}", "What the page reads then: sending.");
        Assert.AreEqual(2, Heard(), "Azure taking the deployment is pushed too.");
        Assert.IsTrue((await setup.PlatformRunQueue.ReadLatestAsync(requestId, CancellationToken.None))!.DeploymentSent);

        int Heard() => setup.Published.Count(e => e is { Kind: RequestEventKind.VerificationChanged } && e.ChangeRequestId == requestId);
    }

    [TestMethod]
    public async Task OnceARunReadsAsExpiredVerifyAgainIsTakenAsThePageOffersIt()
    {
        var setup = new Setup();
        var platform = new PlatformFakes();
        var requestId = await ApprovedByAdminAsync(setup);
        await RunAsync(setup, platform, requestId);
        await setup.PassAsync();
        setup.Time.Advance(PlatformRun.Timeout);
        var read = (await PlatformRuns(setup, platform, AdminApprover).GetAccessAsync(requestId, CancellationToken.None)).LatestRun!;
        Assert.AreEqual(PlatformRunStatus.NotFinished, read.Status, "Arranged: the page reads the run as ended, though no pass wrote it yet.");

        await setup.Runs(new RequestUser(Approver, AppRoles.Approver))
            .VerifyAgainAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);

        Assert.AreEqual(VerificationStatus.Queued, Assert.ContainsSingle(setup.Store.Verifications).Status);
    }
}
