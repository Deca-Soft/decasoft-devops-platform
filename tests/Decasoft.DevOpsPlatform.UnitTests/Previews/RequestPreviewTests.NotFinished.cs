using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Previews;

// A run its pass never finished (DOP-139): taken again before its expiry, stored as not finished after it, never as failed.
public sealed partial class RequestPreviewTests
{
    [TestMethod]
    public async Task ARunWhosePassStoppedOnTheStoppingTokenStaysRunningAndTheNextPassPreviewsIt()
    {
        var setup = new Setup();
        await setup.QueueAsync();
        var hanging = new TaskCompletionSource();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var stoppedPass = setup.Worker(new HangingPreview(hanging)).RunAsync(TestLeases.Timing, stopping.Token);
        await hanging.Task.WaitAsync(TestContext.CancellationToken);

        await stopping.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => stoppedPass);
        var run = setup.Store.Runs.Single();
        var afterStop = $"{run.Status}|{run.FailureCode}|{setup.Store.Notifications.Count}";
        setup.Time.Advance(TimeSpan.FromMinutes(1));
        var nextPass = await setup.RunPassAsync(TestContext.CancellationToken);

        Assert.AreEqual($"{PreviewRunStatus.Running}||0", afterStop, "The stopped pass wrote nothing.");
        Assert.AreEqual($"{PreviewPassEnd.Ran}|1", $"{nextPass.End}|{nextPass.Previewed}");
        Assert.AreEqual($"{PreviewRunStatus.Succeeded}|", $"{run.Status}|{run.FailureCode}");
        Assert.HasCount(1, setup.Preview.Calls);
    }

    [TestMethod]
    public async Task ARunLeftRunningByALostLeaseIsPreviewedByTheNextPassAndTheStoppedPassesLateResultChangesNothing()
    {
        var setup = new Setup();
        var previewRunId = await setup.QueueAsync();
        // The stopped pass took the run and lost its lease before it could write.
        var stopped = (await setup.Runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken))!;

        var nextPass = await setup.RunPassAsync(TestContext.CancellationToken);
        await setup.Runs.FailAsync(previewRunId, stopped.Version, PreviewFailureCodes.Error, azureErrorCode: null, TestContext.CancellationToken);

        var run = setup.Store.Runs.Single();
        Assert.AreEqual($"{PreviewPassEnd.Ran}|1", $"{nextPass.End}|{nextPass.Previewed}");
        Assert.AreEqual($"{PreviewRunStatus.Succeeded}|", $"{run.Status}|{run.FailureCode}");
        Assert.ContainsSingle(setup.Store.Notifications, "The late failure added nothing.");
    }

    [TestMethod]
    public async Task TheStoppedPassesLateResultIsRefusedByTheVersionCheckWhileTheNextPassHoldsTheRun()
    {
        var setup = new Setup();
        var previewRunId = await setup.QueueAsync();
        var stopped = (await setup.Runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken))!;
        var retakeKey = Guid.NewGuid();
        var retaken = (await setup.Runs.ClaimNextAsync(retakeKey, [], TestContext.CancellationToken))!;

        var late = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.Runs.SucceedAsync(previewRunId, stopped.Version, new PreviewResult([]), TestContext.CancellationToken));

        var run = setup.Store.Runs.Single();
        Assert.AreEqual(previewRunId, retaken.PreviewRunId);
        Assert.AreEqual(PreviewErrorCodes.VersionConflict, late.Code);
        Assert.AreEqual($"{PreviewRunStatus.Running}|{retakeKey}|{retaken.Version}", $"{run.Status}|{run.ClaimKey}|{run.Version}");
        Assert.IsEmpty(setup.Store.Notifications);
    }

    [TestMethod]
    public async Task ARunWhoseResultAndFailureBothFailToSaveIsNotTakenAgainByTheSamePass()
    {
        var setup = new Setup();
        setup.Preview.Answer = _ =>
        {
            if (setup.Preview.Calls.Count > 3)
            {
                throw new InvalidOperationException("The pass took the same run in a loop.");
            }

            // Another writer changed the run while Azure answered, so the result and the failure both meet a version conflict.
            var changed = setup.Store.Runs.Single();
            typeof(PreviewRun).GetProperty(nameof(PreviewRun.Version))!.SetValue(changed, changed.Version + 1);
            return new PreviewResult([]);
        };
        await setup.QueueAsync();

        var pass = await setup.RunPassAsync(TestContext.CancellationToken);

        Assert.AreEqual($"{PreviewPassEnd.Ran}|1", $"{pass.End}|{pass.Previewed}");
        Assert.HasCount(1, setup.Preview.Calls);
        Assert.AreEqual(PreviewRunStatus.Running, setup.Store.Runs.Single().Status, "Left for the next pass, or for its expiry.");
    }

    // Nothing else may wake the job before the run expires, and its requester waits for the "didn't finish" notification.
    [TestMethod]
    public async Task ARunWhoseResultAndFailureBothFailToSaveGetsAPassAtItsExpiryThatStoresItAsNotFinishedAndNotifiesOnce()
    {
        var setup = new Setup();
        setup.Preview.Answer = _ =>
        {
            var changed = setup.Store.Runs.Single();
            typeof(PreviewRun).GetProperty(nameof(PreviewRun.Version))!.SetValue(changed, changed.Version + 1);
            return new PreviewResult([]);
        };
        await setup.QueueAsync();
        var run = setup.Store.Runs.Single();

        var first = await setup.RunPassAsync(TestContext.CancellationToken);
        setup.Time.Advance(run.ExpiresAtUtc - setup.Time.GetUtcNow());
        var atExpiry = await setup.RunPassAsync(TestContext.CancellationToken);

        Assert.AreEqual($"{PreviewPassEnd.Ran}|{run.ExpiresAtUtc}", $"{first.End}|{first.RetryAtUtc}");
        Assert.AreEqual($"{PreviewRunStatus.NotFinished}|{PreviewNotFinishedReasons.Interrupted}", $"{run.Status}|{run.FailureCode}");
        Assert.AreEqual(NotificationType.PreviewNotFinished, Assert.ContainsSingle(setup.Store.Notifications).Type);
        Assert.AreEqual($"{PreviewPassEnd.Ran}||1", $"{atExpiry.End}|{atExpiry.RetryAtUtc}|{setup.Preview.Calls.Count}", "Nothing is left open, so nothing more is scheduled.");
    }

    // The process that took the lease over may stop too; this one finishes the run at its expiry if nobody did.
    [TestMethod]
    public async Task APassWhoseLeaseIsTakenOverDuringACallRunsAgainWhenThatRunExpires()
    {
        var setup = new Setup();
        setup.Preview.Answer = _ =>
        {
            setup.Leases.TakeOver(PreviewWorker.LeaseName);
            setup.Time.Advance(TestLeases.Timing.RenewAfter);
            return new PreviewResult([]);
        };
        await setup.QueueAsync();

        var pass = await setup.RunPassAsync(TestContext.CancellationToken);

        var run = setup.Store.Runs.Single();
        Assert.AreEqual($"{PreviewPassEnd.LeaseLost}|{run.ExpiresAtUtc}", $"{pass.End}|{pass.RetryAtUtc}");
        Assert.AreEqual(PreviewRunStatus.Running, run.Status, "The pass that lost its lease wrote nothing.");
    }

    // A what-if given seconds would be cut off and stored as "took too long", though the wait or a restart used up the time.
    [TestMethod]
    [DataRow(false, PreviewNotFinishedReasons.NotStarted, DisplayName = "Still queued")]
    [DataRow(true, PreviewNotFinishedReasons.Interrupted, DisplayName = "Left running by a stopped pass")]
    public async Task ARunWithLessThanAMinuteLeftIsNotTakenAndAPassAtItsExpiryStoresItAsNotFinished(bool takenBefore, string reason)
    {
        var setup = new Setup();
        await setup.QueueAsync();
        if (takenBefore)
        {
            await setup.Runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken);
        }

        var run = setup.Store.Runs.Single();
        setup.Time.Advance(PreviewRun.Timeout - TimeSpan.FromSeconds(59));
        var late = await setup.RunPassAsync(TestContext.CancellationToken);
        var afterLate = run.Status;
        setup.Time.Advance(TimeSpan.FromSeconds(59));
        await setup.RunPassAsync(TestContext.CancellationToken);

        Assert.AreEqual($"0|{run.ExpiresAtUtc}", $"{late.Previewed}|{late.RetryAtUtc}");
        Assert.AreEqual(takenBefore ? PreviewRunStatus.Running : PreviewRunStatus.Queued, afterLate);
        Assert.IsEmpty(setup.Preview.Calls);
        Assert.AreEqual($"{PreviewRunStatus.NotFinished}|{reason}", $"{run.Status}|{run.FailureCode}");
    }

    [TestMethod]
    public async Task ARunWithAMinuteLeftIsStillTaken()
    {
        var setup = new Setup();
        await setup.QueueAsync();
        setup.Time.Advance(PreviewRun.Timeout - TimeSpan.FromMinutes(1));

        var pass = await setup.RunPassAsync(TestContext.CancellationToken);

        Assert.AreEqual($"1|{PreviewRunStatus.Succeeded}", $"{pass.Previewed}|{setup.Store.Runs.Single().Status}");
    }

    // With renewal due only at half the lease, a run taken just before it would start its call with barely half the lease left.
    [TestMethod]
    public async Task EachClaimRenewsTheLeaseSoTheCallThatFollowsHasTheWholeLeaseAhead()
    {
        var setup = new Setup();
        var timing = new JobLeaseTiming(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5) / 2);
        var otherInputs = DeploymentFixture.Inputs(requestId: 50);
        setup.AddRequest(50, otherInputs);
        await setup.QueueAsync();
        await setup.QueueAsync(inputs: otherInputs, changeRequestId: 50);
        List<TimeSpan> leaseLeftAtCall = [];
        setup.Preview.Answer = _ =>
        {
            leaseLeftAtCall.Add(setup.Leases.Row(PreviewWorker.LeaseName)!.Value.ExpiresAtUtc - setup.Time.GetUtcNow());
            setup.Time.Advance(timing.RenewAfter - TimeSpan.FromSeconds(1));
            return new PreviewResult([]);
        };

        var pass = await setup.Worker(setup.Preview).RunAsync(timing, TestContext.CancellationToken);

        Assert.AreEqual(2, pass.Previewed);
        Assert.AreEqual($"{timing.Duration}|{timing.Duration}", string.Join('|', leaseLeftAtCall));
    }

    [TestMethod]
    public async Task ALateResultOfARunThatExpiredAsNotFinishedChangesNothing()
    {
        var setup = new Setup();
        var previewRunId = await setup.QueueAsync();
        var claimed = (await setup.Runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken))!;
        setup.Time.Advance(PreviewRun.Timeout);
        await setup.QueueAsync();
        var notificationsAfterExpiry = setup.Store.Notifications.Count;

        await setup.Runs.SucceedAsync(previewRunId, claimed.Version, new PreviewResult([]), TestContext.CancellationToken);
        await setup.Runs.FailAsync(previewRunId, claimed.Version, PreviewFailureCodes.Error, azureErrorCode: null, TestContext.CancellationToken);

        var run = setup.Store.Runs.Single(r => r.Id == previewRunId);
        Assert.AreEqual($"{PreviewRunStatus.NotFinished}|{PreviewNotFinishedReasons.Interrupted}", $"{run.Status}|{run.FailureCode}");
        Assert.HasCount(notificationsAfterExpiry, setup.Store.Notifications);
    }

    [TestMethod]
    [DataRow(false, DisplayName = "By the claim")]
    [DataRow(true, DisplayName = "By the queue command")]
    public async Task ARunCutOffByAShutdownAndStillRunningAtItsExpiryIsStoredAsInterrupted(bool byQueue)
    {
        var setup = new Setup();
        var cutOff = await setup.QueueAsync();
        await setup.Runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken);
        setup.Time.Advance(PreviewRun.Timeout);

        if (byQueue)
        {
            await setup.QueueAsync();
        }
        else
        {
            await setup.RunPassAsync(TestContext.CancellationToken);
        }

        var run = setup.Store.Runs.Single(r => r.Id == cutOff);
        Assert.AreEqual($"{PreviewRunStatus.NotFinished}|{PreviewNotFinishedReasons.Interrupted}", $"{run.Status}|{run.FailureCode}");
        Assert.IsEmpty(setup.Preview.Calls, "An expired run is never taken again.");
    }
}
