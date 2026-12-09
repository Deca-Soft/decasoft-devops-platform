using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// Recovering a failed run (DOP-192): Retry approves the same version again with a new attempt, a new version reopens it as a draft.
public sealed partial class ChangeRequestDomainTests
{
    [TestMethod]
    public void RetryApprovesTheSameVersionAgainWithANewAttemptNotRunYet()
    {
        var request = InStatus(ChangeRequestStatus.Failed);
        var decisions = request.Decisions.Count;
        var key = Guid.NewGuid();

        var run = request.Retry(request.Version, key, approvals: 1, isProduction: false);

        Assert.AreEqual($"{ChangeRequestStatus.Approved}|1|{HashA}|2|{decisions}", $"{request.Status}|{request.VersionCount}|{request.LatestBundleHash}|{request.LatestVersionRuns}|{request.Decisions.Count}");
        Assert.AreEqual($"{key}|1|2|||", $"{run.CreationKey}|{run.VersionNumber}|{run.Attempt}|{run.MarkedByUserId}|{run.MarkedAtUtc}|");
    }

    [TestMethod]
    public void MarkAsRunAfterARetryMarksTheAttemptTheRetryAdded()
    {
        var request = InStatus(ChangeRequestStatus.Failed);
        var retried = request.Retry(request.Version, Guid.NewGuid(), approvals: 1, isProduction: false);

        var marked = request.MarkRun(request.Version, Guid.NewGuid(), Approver, approvals: 1, isProduction: false, At);

        Assert.AreSame(retried, marked);
        Assert.AreEqual($"{ChangeRequestStatus.Run}|2|2|{Approver}|{At}", $"{request.Status}|{request.Runs.Count}|{marked.Attempt}|{marked.MarkedByUserId}|{marked.MarkedAtUtc}");
    }

    [TestMethod]
    public void ARetryThatWouldMakeAttemptTwentyOneIsRefusedAndChangesNothing()
    {
        var request = InStatus(ChangeRequestStatus.Failed);
        for (var attempt = 2; attempt <= ChangeRequestRun.MaxAttemptsPerVersion; attempt++)
        {
            request.Retry(request.Version, Guid.NewGuid(), approvals: 1, isProduction: false);
            request.MarkRun(request.Version, Guid.NewGuid(), Requester, approvals: 1, isProduction: false, At);
            request.MarkFailed(request.Version);
        }

        var version = request.Version;

        Assert.AreEqual(ChangeRequestErrorCodes.TooManyRuns, Code(() => request.Retry(version, Guid.NewGuid(), approvals: 1, isProduction: false)));
        Assert.AreEqual($"{ChangeRequestStatus.Failed}|{version}|20|20", $"{request.Status}|{request.Version}|{request.LatestVersionRuns}|{request.Runs.Count}");
    }

    [TestMethod]
    [DataRow(true, 1)]
    [DataRow(false, 0)]
    public void ARetryIsRefusedWhenTheApprovalsNoLongerMeetTheEnvironmentNow(bool isProduction, int approvals)
    {
        var request = InStatus(ChangeRequestStatus.Failed);
        var version = request.Version;

        Assert.AreEqual(ChangeRequestErrorCodes.ApprovalsMissing, Code(() => request.Retry(version, Guid.NewGuid(), approvals, isProduction)));
        Assert.AreEqual($"{ChangeRequestStatus.Failed}|{version}|1", $"{request.Status}|{request.Version}|{request.Runs.Count}");
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Draft)]
    [DataRow(ChangeRequestStatus.Submitted)]
    [DataRow(ChangeRequestStatus.Approved)]
    [DataRow(ChangeRequestStatus.Run)]
    [DataRow(ChangeRequestStatus.Verified)]
    public void OnlyAFailedRequestIsRetried(ChangeRequestStatus status)
    {
        var request = InStatus(status);
        var version = request.Version;

        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => request.Retry(version, Guid.NewGuid(), approvals: 1, isProduction: false)));
        Assert.AreEqual($"{status}|{version}", $"{request.Status}|{request.Version}");
    }

    [TestMethod]
    public void ANewVersionOnAFailedRequestReopensItAsADraftWithNoRunsOfTheNewVersion()
    {
        var request = InStatus(ChangeRequestStatus.Failed);

        var added = request.AddVersion(request.Version, Guid.NewGuid(), Requester, HashB, Parameters, At);

        Assert.AreEqual($"2|{ChangeRequestStatus.Draft}|2|{HashB}|0", $"{added.Number}|{request.Status}|{request.VersionCount}|{request.LatestBundleHash}|{request.LatestVersionRuns}");
        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => request.MarkRun(request.Version, Guid.NewGuid(), Requester, approvals: 1, isProduction: false, At)));
    }

    [TestMethod]
    public void AFailedRequestRefusesEveryChangeButRetryANewVersionAndAVerification()
    {
        var request = InStatus(ChangeRequestStatus.Failed);
        var version = request.Version;

        var codes = new[]
        {
            Code(() => request.Submit(version)),
            Code(() => request.Approve(version, Guid.NewGuid(), Approver, HashA, isProduction: false, At)),
            Code(() => request.Reject(version, Guid.NewGuid(), Approver, HashA, isProduction: false, At)),
            Code(() => request.Cancel(version)),
            Code(() => request.MarkRun(version, Guid.NewGuid(), Requester, approvals: 1, isProduction: false, At)),
            Code(() => request.MarkFailed(version)),
        };

        Assert.IsTrue(codes.All(code => code == ChangeRequestErrorCodes.NotAllowedInStatus), string.Join(", ", codes));
        Assert.DoesNotContain(ChangeRequestStatus.Failed, ChangeRequest.OpenStatuses);
    }
}
