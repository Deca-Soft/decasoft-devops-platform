using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.UnitTests.Domain;

// What a recorded verification counts as a difference (docs/05 first layer, DOP-191 question 1), and what it keeps.
[TestClass]
public sealed partial class RunVerificationDomainTests
{
    private const string Storage = "/subscriptions/0000/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/st1";
    private const string Outside = "/subscriptions/0000/resourceGroups/rg/providers/Microsoft.KeyVault/vaults/kv-not-in-the-request";
    private static readonly string Hash = new('a', 64);
    private static readonly DateTimeOffset At = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void NoChangeAndAModifyWhoseEveryPropertyHasNoEffectAreNoDifference()
    {
        var verification = Recorded(
            new ComparedChange(Storage, PreviewChangeKind.Modify, [new("properties.encryption", PropertyChangeKind.NoEffect), new("tags", PropertyChangeKind.NoEffect)]),
            new ComparedChange(Storage + "2", PreviewChangeKind.NoChange, []));

        Assert.AreEqual($"{VerificationStatus.Verified}|0|2", $"{verification.Status}|{verification.DifferenceCount}|{verification.NoDifferenceCount}");
        Assert.IsEmpty(verification.Changes);
    }

    [TestMethod]
    public void AModifyWithOnePropertyThatChangesIsADifferenceAndOnlyThatPathIsKept()
    {
        var verification = Recorded(
            new ComparedChange(Storage, PreviewChangeKind.Modify, [new("properties.minimumTlsVersion", PropertyChangeKind.Modify), new("tags", PropertyChangeKind.NoEffect)]));

        var change = Assert.ContainsSingle(verification.Changes);
        Assert.AreEqual(VerificationStatus.Differences, verification.Status);
        Assert.AreEqual($"{Storage}|{PreviewChangeKind.Modify}|properties.minimumTlsVersion|{PropertyChangeKind.Modify}", $"{change.ResourceId}|{change.Kind}|{change.PropertyPath}|{change.PropertyChange}");
    }

    [TestMethod]
    [DataRow(PreviewChangeKind.Create)]
    [DataRow(PreviewChangeKind.Delete)]
    public void ACreateOrADeleteIsAlwaysADifference(PreviewChangeKind kind)
    {
        var verification = Recorded(new ComparedChange(Storage, kind, []), new ComparedChange(Storage + "2", PreviewChangeKind.NoChange, []));

        Assert.AreEqual($"{VerificationStatus.Differences}|1", $"{verification.Status}|{verification.DifferenceCount}");
        Assert.AreEqual(kind, Assert.ContainsSingle(verification.Changes).Kind);
    }

    [TestMethod]
    [DataRow(PreviewChangeKind.Deploy)]
    [DataRow(PreviewChangeKind.Unsupported)]
    [DataRow(PreviewChangeKind.Unknown)]
    [DataRow((PreviewChangeKind)99)]
    public void AChangeAzureCouldNotCompareEndsTheVerificationAsCouldNotVerifyNeverVerified(PreviewChangeKind kind)
    {
        var verification = Recorded(new ComparedChange(Storage, kind, []), new ComparedChange(Storage + "2", PreviewChangeKind.NoChange, []));

        Assert.AreEqual($"{VerificationStatus.CouldNotVerify}|{VerificationFailureCodes.NotComparable}|1", $"{verification.Status}|{verification.FailureCode}|{verification.NotComparableCount}");
    }

    [TestMethod]
    public void IgnoredResourcesAreCountedAndNeverStored()
    {
        var verification = Recorded(new ComparedChange(Outside, PreviewChangeKind.Ignore, []), new ComparedChange(Outside + "2", PreviewChangeKind.Ignore, []), new ComparedChange(Storage, PreviewChangeKind.NoChange, []));

        Assert.AreEqual($"{VerificationStatus.Verified}|2", $"{verification.Status}|{verification.NotComparedCount}");
        Assert.IsFalse(verification.Changes.Any(change => change.ResourceId.StartsWith(Outside, StringComparison.Ordinal)));
    }

    [TestMethod]
    public void TheStacksAppliedAndFailedResourcesAreRecordedFailedFirst()
    {
        var stack = new StackReading("failed", [
            new StackResource(Storage, StackResourceState.Applied, ErrorCode: null),
            new StackResource(Storage + "2", StackResourceState.Failed, "QuotaExceeded"),
            new StackResource(Storage + "3", StackResourceState.Failed, "an Azure message, not a code"),
        ]);

        var verification = Recorded(stack, new ComparedChange(Storage, PreviewChangeKind.NoChange, []));

        Assert.AreEqual($"True|failed|1|2", $"{verification.StackFound}|{verification.StackProvisioningState}|{verification.AppliedCount}|{verification.FailedCount}");
        Assert.AreEqual(
            $"{Storage}2 Failed QuotaExceeded;{Storage}3 Failed ;{Storage} Applied ",
            string.Join(';', verification.StackResources.Select(r => $"{r.ResourceId} {r.State} {r.ErrorCode}")));
    }

    [TestMethod]
    public void AStackAzureDoesNotHaveIsRecordedAsNotFound()
    {
        var verification = Recorded(stack: null, new ComparedChange(Storage, PreviewChangeKind.Create, []));

        Assert.AreEqual($"False|{VerificationStatus.CouldNotVerify}", $"{verification.StackFound}|{verification.Status}");
    }

    [TestMethod]
    public void ARecordedResultSaysTheTemplateHashWasNotChecked()
    {
        var verification = Recorded(new ComparedChange(Storage, PreviewChangeKind.NoChange, []));

        Assert.AreEqual(TemplateHashChecks.NotChecked, verification.TemplateHashCheck);
    }

    [TestMethod]
    public void AResultThatArrivesAtTheExpiryIsTimedOutNotAResult()
    {
        var verification = Started();

        verification.Record(verification.Version, [new ComparedChange(Storage, PreviewChangeKind.NoChange, [])], stack: null, verification.ExpiresAtUtc);

        Assert.AreEqual($"{VerificationStatus.CouldNotVerify}|{VerificationFailureCodes.TimedOut}", $"{verification.Status}|{verification.FailureCode}");
    }

    [TestMethod]
    public void AnExpiredVerificationIsNotFinishedNeverCouldNotVerify()
    {
        var queued = RunVerification.Queue(Guid.NewGuid(), 40, 1, 1, Hash, 7, At);
        var started = Started();

        queued.Expire(queued.Version, queued.ExpiresAtUtc);
        started.Expire(started.Version, started.ExpiresAtUtc);

        Assert.AreEqual($"{VerificationStatus.NotFinished}|{VerificationNotFinishedReasons.NotStarted}", $"{queued.Status}|{queued.FailureCode}");
        Assert.AreEqual($"{VerificationStatus.NotFinished}|{VerificationNotFinishedReasons.Interrupted}", $"{started.Status}|{started.FailureCode}");
    }

    [TestMethod]
    public void ALateResultOfAFinishedVerificationIsRefused()
    {
        var verification = Started();
        var taken = verification.Version;
        verification.Expire(taken, verification.ExpiresAtUtc);

        var error = Assert.ThrowsExactly<DomainException>(() => verification.Record(taken, [], stack: null, verification.ExpiresAtUtc));

        Assert.AreEqual(VerificationErrorCodes.VersionConflict, error.Code);
    }

    [TestMethod]
    public void AFailureCodeThatIsNotAPlatformCodeIsStoredAsError()
    {
        var verification = Started();

        verification.Fail(verification.Version, "Azure said: the template is bad", "Not A Code", At.AddMinutes(1));

        Assert.AreEqual($"{VerificationStatus.CouldNotVerify}|{VerificationFailureCodes.Error}|", $"{verification.Status}|{verification.FailureCode}|{verification.AzureErrorCode}");
    }

    [TestMethod]
    public void AFailedRequestIsMarkedVerifiedByVerifyAgainButNotFailedTwice()
    {
        var request = FailedRequest();

        request.MarkVerified(request.Version);

        Assert.AreEqual(ChangeRequestStatus.Verified, request.Status);
        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Assert.ThrowsExactly<DomainException>(() => FailedRequest().MarkFailed(0)).Code);
    }

    private static ChangeRequest FailedRequest()
    {
        var request = (ChangeRequest)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ChangeRequest));
        typeof(ChangeRequest).GetProperty(nameof(ChangeRequest.Status))!.SetValue(request, ChangeRequestStatus.Failed);
        return request;
    }

    private static RunVerification Started()
    {
        var verification = RunVerification.Queue(Guid.NewGuid(), 40, 1, 1, Hash, 7, At);
        verification.Start(verification.Version, Guid.NewGuid(), At.AddMinutes(1));
        return verification;
    }

    private static RunVerification Recorded(params ComparedChange[] changes) => Recorded(new StackReading("succeeded", []), changes);

    private static RunVerification Recorded(StackReading? stack, params ComparedChange[] changes)
    {
        var verification = Started();
        verification.Record(verification.Version, changes, stack, At.AddMinutes(2));
        return verification;
    }
}
