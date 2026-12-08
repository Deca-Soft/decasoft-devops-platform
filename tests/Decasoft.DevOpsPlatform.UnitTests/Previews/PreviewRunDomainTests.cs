using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;

namespace Decasoft.DevOpsPlatform.UnitTests.Previews;

[TestClass]
public sealed class PreviewRunDomainTests
{
    private static readonly string Hash = new('a', 64);
    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void AQueuedOrRunningRunReadsAsNotFinishedFromItsExpiryOn()
    {
        var run = Queued();
        var expires = run.ExpiresAtUtc;

        Assert.AreEqual(At + PreviewRun.Timeout, expires);
        Assert.AreEqual(PreviewRunStatus.Queued, PreviewRun.StatusAt(PreviewRunStatus.Queued, expires, expires.AddTicks(-1)));
        Assert.AreEqual(PreviewRunStatus.NotFinished, PreviewRun.StatusAt(PreviewRunStatus.Queued, expires, expires));
        Assert.AreEqual(PreviewRunStatus.NotFinished, PreviewRun.StatusAt(PreviewRunStatus.Running, expires, expires.AddDays(1)));
        Assert.AreEqual(PreviewRunStatus.Succeeded, PreviewRun.StatusAt(PreviewRunStatus.Succeeded, expires, expires.AddDays(1)), "A finished run keeps its status.");
        Assert.AreEqual(PreviewRunStatus.Failed, PreviewRun.StatusAt(PreviewRunStatus.Failed, expires, expires.AddDays(1)), "A failure the worker recorded stays a failure.");
    }

    [TestMethod]
    public void AnExpiredRunThatNoPassStartedIsStoredAsNotFinishedNotStarted()
    {
        var run = Queued();

        run.Expire(run.Version, run.ExpiresAtUtc);

        Assert.AreEqual(
            $"{PreviewRunStatus.NotFinished}|{PreviewNotFinishedReasons.NotStarted}|{run.ExpiresAtUtc}|1",
            $"{run.Status}|{run.FailureCode}|{run.FinishedAtUtc}|{run.Version}");
    }

    [TestMethod]
    public void AnExpiredRunThatAPassStartedIsStoredAsNotFinishedInterruptedNeverAsTimedOut()
    {
        var run = Running();

        run.Expire(run.Version, run.ExpiresAtUtc.AddMinutes(3));

        Assert.AreEqual($"{PreviewRunStatus.NotFinished}|{PreviewNotFinishedReasons.Interrupted}|", $"{run.Status}|{run.FailureCode}|{run.AzureErrorCode}");
    }

    [TestMethod]
    public void ARunIsNotExpiredBeforeItsExpiryNorOnceFinishedNorFromAStaleRead()
    {
        var early = Queued();
        var finished = Running();
        finished.Succeed(finished.Version, [], At.AddMinutes(1));
        var stale = Queued();

        var codes = new[]
        {
            Code(() => early.Expire(early.Version, early.ExpiresAtUtc.AddTicks(-1))),
            Code(() => finished.Expire(finished.Version, finished.ExpiresAtUtc)),
            Code(() => stale.Expire(stale.Version + 1, stale.ExpiresAtUtc)),
        };

        CollectionAssert.AreEqual(new[] { PreviewErrorCodes.NotAllowedInStatus, PreviewErrorCodes.NotAllowedInStatus, PreviewErrorCodes.VersionConflict }, codes);
        Assert.AreEqual($"{PreviewRunStatus.Queued}|{PreviewRunStatus.Succeeded}|{PreviewRunStatus.Queued}", $"{early.Status}|{finished.Status}|{stale.Status}");
    }

    // A running row a claim finds is an orphan: the lease is exclusive, so the pass that started it has stopped.
    [TestMethod]
    public void ARunningRunTakenAgainGetsANewClaimKeyStartTimeAndVersionAndKeepsItsExpiry()
    {
        var run = Running();
        var stoppedPassVersion = run.Version;
        var retakeKey = Guid.NewGuid();

        run.Start(run.Version, retakeKey, At.AddMinutes(4));
        var lateResult = Assert.ThrowsExactly<DomainException>(() => run.Succeed(stoppedPassVersion, [], At.AddMinutes(5)));

        Assert.AreEqual(
            $"{PreviewRunStatus.Running}|{retakeKey}|{At.AddMinutes(4)}|{stoppedPassVersion + 1}|{At + PreviewRun.Timeout}",
            $"{run.Status}|{run.ClaimKey}|{run.StartedAtUtc}|{run.Version}|{run.ExpiresAtUtc}");
        Assert.AreEqual(PreviewErrorCodes.VersionConflict, lateResult.Code);
        Assert.AreEqual(PreviewRunStatus.Running, run.Status, "The stopped pass's late result changed nothing.");
    }

    // Only the worker that ran the call writes a failure; a run no pass started never failed (R3).
    [TestMethod]
    public void ARunNoPassStartedCanNotFail()
    {
        var run = Queued();

        var error = Assert.ThrowsExactly<DomainException>(() => run.Fail(run.Version, PreviewFailureCodes.TimedOut, azureErrorCode: null, run.ExpiresAtUtc));

        Assert.AreEqual(PreviewErrorCodes.NotAllowedInStatus, error.Code);
        Assert.AreEqual(PreviewRunStatus.Queued, run.Status);
    }

    [TestMethod]
    public void AResultArrivingAtTheExpiryIsRecordedAsTimedOutNotAsASuccess()
    {
        var run = Running();

        run.Succeed(run.Version, [new("/subscriptions/x/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/st", PreviewChangeKind.Create)], run.ExpiresAtUtc);

        Assert.AreEqual($"{PreviewRunStatus.Failed}|{PreviewFailureCodes.TimedOut}|0|0", $"{run.Status}|{run.FailureCode}|{run.CreateCount}|{run.Changes.Count}");
    }

    [TestMethod]
    public void AnExpiredRunIsNotStarted()
    {
        var run = Queued();

        var error = Assert.ThrowsExactly<DomainException>(() => run.Start(run.Version, Guid.NewGuid(), run.ExpiresAtUtc));

        Assert.AreEqual(PreviewErrorCodes.NotAllowedInStatus, error.Code);
        Assert.AreEqual(PreviewRunStatus.Queued, run.Status);
    }

    [TestMethod]
    public void ARunWithLessThanAMinuteLeftIsNotStartedNorTakenAgain()
    {
        var queued = Queued();
        var running = Running();
        var late = queued.ExpiresAtUtc - TimeSpan.FromSeconds(59);

        var notStarted = Assert.ThrowsExactly<DomainException>(() => queued.Start(queued.Version, Guid.NewGuid(), late));
        var notRetaken = Assert.ThrowsExactly<DomainException>(() => running.Start(running.Version, Guid.NewGuid(), late));

        Assert.AreEqual($"{PreviewErrorCodes.NotAllowedInStatus}|{PreviewErrorCodes.NotAllowedInStatus}", $"{notStarted.Code}|{notRetaken.Code}");
        Assert.AreEqual($"{PreviewRunStatus.Queued}|{PreviewRunStatus.Running}", $"{queued.Status}|{running.Status}");
    }

    [TestMethod]
    public void ASuccessCountsEveryKindAndStoresDeletesFirstUpToTheCap()
    {
        var run = Running();
        var changes = Enumerable.Range(0, PreviewRun.MaxStoredChanges)
            .Select(n => new PreviewChange($"/subscriptions/x/resourceGroups/rg/providers/Microsoft.Web/sites/s{n}", PreviewChangeKind.NoChange))
            .Append(new PreviewChange("/subscriptions/x/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/gone", PreviewChangeKind.Delete))
            .Append(new PreviewChange(string.Empty, PreviewChangeKind.Modify))
            .Append(new PreviewChange(new string('x', PreviewRun.ResourceIdMaxLength + 1), PreviewChangeKind.Create))
            .Append(new PreviewChange("/subscriptions/x/odd", (PreviewChangeKind)99))
            .ToList();

        run.Succeed(run.Version, changes, At.AddMinutes(1));

        Assert.AreEqual(
            $"{PreviewRunStatus.Succeeded}|create 1|delete 1|modify 1|nochange {PreviewRun.MaxStoredChanges}|unknown 1|hasDelete True",
            $"{run.Status}|create {run.CreateCount}|delete {run.DeleteCount}|modify {run.ModifyCount}|nochange {run.NoChangeCount}|unknown {run.UnknownCount}|hasDelete {run.HasDelete}");
        Assert.HasCount(PreviewRun.MaxStoredChanges, run.Changes);
        Assert.AreEqual(PreviewChangeKind.Delete, run.Changes.First().Kind, "A delete is kept even when the cap cuts the list.");
        Assert.AreEqual(changes.Count - PreviewRun.MaxStoredChanges, run.ChangesOmitted);
        Assert.IsTrue(run.Changes.All(change => Enum.IsDefined(change.Kind)), "An unknown change type is stored as Unknown, which the column accepts.");
    }

    [TestMethod]
    [DataRow("InvalidTemplateDeployment", "InvalidTemplateDeployment")]
    [DataRow("Microsoft.Storage:AccountNameInvalid", "Microsoft.Storage:AccountNameInvalid")]
    [DataRow("The storage account named stbilling01 is already taken.", null)]
    [DataRow("Code\nwith a line break", null)]
    [DataRow("", null)]
    public void AFailureKeepsAnAzureErrorCodeAndNothingThatReadsAsText(string azureErrorCode, string? stored)
    {
        var run = Running();

        run.Fail(run.Version, PreviewFailureCodes.AzureError, azureErrorCode, At.AddMinutes(1));

        Assert.AreEqual($"{PreviewRunStatus.Failed}|{PreviewFailureCodes.AzureError}|{stored}", $"{run.Status}|{run.FailureCode}|{run.AzureErrorCode}");
    }

    [TestMethod]
    public void AFailureCodeThatIsNotAPlatformCodeIsStoredAsAnError()
    {
        var run = Running();

        run.Fail(run.Version, "Something Azure said", azureErrorCode: null, At.AddMinutes(1));

        Assert.AreEqual(PreviewFailureCodes.Error, run.FailureCode);
    }

    [TestMethod]
    public void EveryChangeRaisesTheVersionAndAStaleOneIsRefused()
    {
        var run = Queued();
        run.Start(0, Guid.NewGuid(), At);

        var stale = Assert.ThrowsExactly<DomainException>(() => run.Succeed(0, [], At));
        run.Succeed(1, [], At);
        var twice = Assert.ThrowsExactly<DomainException>(() => run.Fail(2, PreviewFailureCodes.Error, null, At));

        Assert.AreEqual($"{PreviewErrorCodes.VersionConflict}|{PreviewErrorCodes.NotAllowedInStatus}|2", $"{stale.Code}|{twice.Code}|{run.Version}");
    }

    [TestMethod]
    public void AQueuedRunNeedsItsKeyReferencesAndBundleHash()
    {
        var codes = new[]
        {
            Code(() => PreviewRun.Queue(Guid.Empty, 1, 1, Hash, 7, "{}", At)),
            Code(() => PreviewRun.Queue(Guid.NewGuid(), 0, 1, Hash, 7, "{}", At)),
            Code(() => PreviewRun.Queue(Guid.NewGuid(), 1, 1, Hash.ToUpperInvariant(), 7, "{}", At)),
            Code(() => PreviewRun.Queue(Guid.NewGuid(), 1, 1, Hash, 7, new string('x', PreviewRun.DeploymentMaxLength + 1), At)),
        };

        CollectionAssert.AreEqual(
            new[] { PreviewErrorCodes.CreationKeyRequired, PreviewErrorCodes.ReferenceInvalid, PreviewErrorCodes.ReferenceInvalid, PreviewErrorCodes.DeploymentInvalid },
            codes);
    }

    private static PreviewRun Queued() => PreviewRun.Queue(Guid.NewGuid(), 1, 1, Hash, 7, "{}", At);

    private static PreviewRun Running()
    {
        var run = Queued();
        run.Start(run.Version, Guid.NewGuid(), At);
        return run;
    }

    private static string Code(Action action) => Assert.ThrowsExactly<DomainException>(action).Code;
}
