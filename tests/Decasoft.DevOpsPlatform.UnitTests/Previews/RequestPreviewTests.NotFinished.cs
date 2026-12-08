using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;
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
