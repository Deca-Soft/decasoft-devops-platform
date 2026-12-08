using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

[TestClass]
public sealed class ChangeRequestDomainTests
{
    private const int Requester = 7;
    private const int Approver = 9;
    private static readonly string HashA = new('a', 64);
    private static readonly string HashB = new('b', 64);
    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly ParameterSource[] Parameters = [new("accountName", ParameterProvenance.Person), new("skuName", ParameterProvenance.Person)];

    [TestMethod]
    public void EveryMethodRaisesTheVersionByOne()
    {
        var request = NewRequest();
        var seen = new List<string> { $"Create {request.Version}" };

        request.AddVersion(request.Version, Guid.NewGuid(), Requester, HashA, Parameters, At);
        seen.Add($"AddVersion {request.Version}");
        request.Submit(request.Version);
        seen.Add($"Submit {request.Version}");
        request.Approve(request.Version, Guid.NewGuid(), Approver, HashA, isProduction: false, At);
        seen.Add($"Approve {request.Version}");
        request.AddVersion(request.Version, Guid.NewGuid(), Requester, HashB, Parameters, At);
        seen.Add($"AddVersion {request.Version}");
        request.Submit(request.Version);
        seen.Add($"Submit {request.Version}");
        request.Reject(request.Version, Guid.NewGuid(), Approver, HashB, isProduction: false, At);
        seen.Add($"Reject {request.Version}");

        var cancelled = NewRequest();
        cancelled.Cancel(cancelled.Version);
        seen.Add($"Cancel {cancelled.Version}");
        var run = Approved();
        run.MarkRun(run.Version, Guid.NewGuid(), Requester, approvals: 1, isProduction: false, At);
        seen.Add($"MarkRun {run.Version}");

        Assert.AreEqual("Create 0;AddVersion 1;Submit 2;Approve 3;AddVersion 4;Submit 5;Reject 6;Cancel 1;MarkRun 4", string.Join(';', seen));
    }

    [TestMethod]
    public void EveryMethodRefusesAStaleVersionAndChangesNothing()
    {
        var draft = NewRequest();
        draft.AddVersion(0, Guid.NewGuid(), Requester, HashA, Parameters, At);
        var submitted = Submitted();
        var approved = Approved();

        var codes = new[]
        {
            Code(() => draft.AddVersion(0, Guid.NewGuid(), Requester, HashB, Parameters, At)),
            Code(() => draft.Submit(0)),
            Code(() => draft.Cancel(0)),
            Code(() => submitted.Approve(1, Guid.NewGuid(), Approver, HashA, isProduction: false, At)),
            Code(() => submitted.Reject(1, Guid.NewGuid(), Approver, HashA, isProduction: false, At)),
            Code(() => approved.MarkRun(2, Guid.NewGuid(), Requester, approvals: 1, isProduction: false, At)),
        };

        Assert.IsTrue(codes.All(code => code == ChangeRequestErrorCodes.VersionConflict), string.Join(", ", codes));
        Assert.AreEqual("Draft|1|1|Submitted|2|0", $"{draft.Status}|{draft.Version}|{draft.VersionCount}|{submitted.Status}|{submitted.Version}|{submitted.Decisions.Count}");
        Assert.AreEqual("Approved|3", $"{approved.Status}|{approved.Version}");
    }

    [TestMethod]
    public void TheRequesterCanNeitherApproveNorRejectTheirOwnRequest()
    {
        var request = Submitted();

        var approve = Assert.ThrowsExactly<DomainException>(() => request.Approve(request.Version, Guid.NewGuid(), Requester, HashA, isProduction: false, At));
        var reject = Assert.ThrowsExactly<DomainException>(() => request.Reject(request.Version, Guid.NewGuid(), Requester, HashA, isProduction: false, At));

        Assert.AreEqual($"{ChangeRequestErrorCodes.ApproverIsRequester}|{DomainErrorKind.Forbidden}", $"{approve.Code}|{approve.Kind}");
        Assert.AreEqual(ChangeRequestErrorCodes.ApproverIsRequester, reject.Code);
        Assert.AreEqual("Submitted|2|0", $"{request.Status}|{request.Version}|{request.Decisions.Count}");
    }

    [TestMethod]
    public void ADecisionOnABundleOtherThanTheLatestIsRefused()
    {
        var request = Submitted();

        var approve = Assert.ThrowsExactly<DomainException>(() => request.Approve(request.Version, Guid.NewGuid(), Approver, HashB, isProduction: false, At));
        var reject = Assert.ThrowsExactly<DomainException>(() => request.Reject(request.Version, Guid.NewGuid(), Approver, HashB, isProduction: false, At));

        Assert.AreEqual($"{ChangeRequestErrorCodes.BundleChanged}|{ChangeRequestErrorCodes.BundleChanged}", $"{approve.Code}|{reject.Code}");
        Assert.AreEqual(ChangeRequestStatus.Submitted, request.Status);
    }

    [TestMethod]
    public void ADecisionRecordsTheVersionItsBundleAndTheRequester()
    {
        var request = Submitted();
        var key = Guid.NewGuid();

        var decision = request.Approve(request.Version, key, Approver, HashA, isProduction: false, At.ToOffset(TimeSpan.FromHours(2)));

        Assert.AreEqual(
            $"{key}|Approved|1|{HashA}|{Approver}|{Requester}|{At}",
            $"{decision.CreationKey}|{decision.Outcome}|{decision.VersionNumber}|{decision.BundleHash}|{decision.ApproverUserId}|{decision.RequesterUserId}|{decision.DecidedAtUtc}");
        Assert.AreEqual(TimeSpan.Zero, decision.DecidedAtUtc.Offset);
        Assert.AreSame(decision, Assert.ContainsSingle(request.Decisions));
        Assert.AreEqual(ChangeRequestStatus.Approved, request.Status);
    }

    [TestMethod]
    public void ANewVersionOfAnApprovedRequestSupersedesTheApprovalAndNeedsSubmittingAgain()
    {
        var request = Submitted();
        request.Approve(request.Version, Guid.NewGuid(), Approver, HashA, isProduction: false, At);
        var later = At.AddHours(1);

        var second = request.AddVersion(request.Version, Guid.NewGuid(), Requester, HashB, Parameters, later);

        var first = request.Versions.Single(v => v.Number == 1);
        Assert.AreEqual($"{later}|", $"{first.SupersededAtUtc}|{second.SupersededAtUtc}");
        Assert.AreEqual($"Draft|2|{HashB}|1", $"{request.Status}|{request.VersionCount}|{request.LatestBundleHash}|{request.Decisions.Count}");
        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => request.Approve(request.Version, Guid.NewGuid(), Approver, HashB, isProduction: false, At)));
    }

    [TestMethod]
    public void ANewVersionOfASubmittedRequestNeedsSubmittingAgainAndSupersedesNothing()
    {
        var request = Submitted();

        request.AddVersion(request.Version, Guid.NewGuid(), Requester, HashB, Parameters, At);

        Assert.AreEqual("Draft|2", $"{request.Status}|{request.VersionCount}");
        Assert.IsTrue(request.Versions.All(v => v.SupersededAtUtc is null));
    }

    [TestMethod]
    public void AVersionKeepsItsNumberHashAuthorAndParameterProvenance()
    {
        var request = NewRequest();
        var key = Guid.NewGuid();

        var version = request.AddVersion(0, key, Requester, HashA, Parameters, At);

        Assert.AreEqual($"{key}|1|{HashA}|{Requester}|{At}", $"{version.CreationKey}|{version.Number}|{version.BundleHash}|{version.AuthorUserId}|{version.CreatedAtUtc}");
        Assert.AreEqual("accountName:Person;skuName:Person", string.Join(';', version.Parameters.Select(p => $"{p.Name}:{p.Provenance}")));
        Assert.AreEqual($"1|{HashA}", $"{request.VersionCount}|{request.LatestBundleHash}");
    }

    [TestMethod]
    public void ARequestNeedsAVersionBeforeItIsSubmitted()
    {
        var request = NewRequest();

        Assert.AreEqual(ChangeRequestErrorCodes.NoVersion, Code(() => request.Submit(0)));
        Assert.AreEqual(ChangeRequestStatus.Draft, request.Status);
    }

    [TestMethod]
    public void OnlyASubmittedRequestIsDecidedOnAndOnlyADraftIsSubmitted()
    {
        var draft = NewRequest();
        draft.AddVersion(0, Guid.NewGuid(), Requester, HashA, Parameters, At);
        var submitted = Submitted();

        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => draft.Approve(draft.Version, Guid.NewGuid(), Approver, HashA, isProduction: false, At)));
        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => draft.Reject(draft.Version, Guid.NewGuid(), Approver, HashA, isProduction: false, At)));
        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => submitted.Submit(submitted.Version)));
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Rejected)]
    [DataRow(ChangeRequestStatus.Cancelled)]
    [DataRow(ChangeRequestStatus.Run)]
    [DataRow(ChangeRequestStatus.Verified)]
    [DataRow(ChangeRequestStatus.Failed)]
    public void AClosedRequestRefusesEveryChange(ChangeRequestStatus closed)
    {
        var request = InStatus(closed);

        var version = request.Version;
        var codes = new[]
        {
            Code(() => request.AddVersion(version, Guid.NewGuid(), Requester, HashB, Parameters, At)),
            Code(() => request.Submit(version)),
            Code(() => request.Approve(version, Guid.NewGuid(), Approver, HashA, isProduction: false, At)),
            Code(() => request.Reject(version, Guid.NewGuid(), Approver, HashA, isProduction: false, At)),
            Code(() => request.Cancel(version)),
            Code(() => request.MarkRun(version, Guid.NewGuid(), Requester, approvals: 1, isProduction: false, At)),
        };

        // A run request is closed to the request's own changes; only its check, verified or failed, follows (DOP-100). Verify again
        // may still turn a failed request verified (DOP-191).
        if (closed != ChangeRequestStatus.Run)
        {
            codes = [.. codes, Code(() => request.MarkFailed(version))];
        }

        if (closed is not (ChangeRequestStatus.Run or ChangeRequestStatus.Failed))
        {
            codes = [.. codes, Code(() => request.MarkVerified(version))];
        }

        Assert.IsTrue(codes.All(code => code == ChangeRequestErrorCodes.NotAllowedInStatus), string.Join(", ", codes));
        Assert.AreEqual($"{closed}|{version}", $"{request.Status}|{request.Version}");
        Assert.DoesNotContain(closed, ChangeRequest.OpenStatuses);
    }

    [TestMethod]
    public void AnApprovedRequestCanStillBeCancelled()
    {
        var request = Approved();

        request.Cancel(request.Version);

        Assert.AreEqual(ChangeRequestStatus.Cancelled, request.Status);
    }

    [TestMethod]
    public void AnApprovedRequestMarkedAsRunIsRunAndKeepsItsApprovedVersion()
    {
        var request = Approved();

        request.MarkRun(request.Version, Guid.NewGuid(), Requester, approvals: 1, isProduction: false, At);

        Assert.AreEqual($"Run|4|1|{HashA}|1", $"{request.Status}|{request.Version}|{request.VersionCount}|{request.LatestBundleHash}|{request.Decisions.Count}");
        Assert.DoesNotContain(ChangeRequestStatus.Run, ChangeRequest.OpenStatuses, "A run request frees its stack: a rollback is a new request (docs/06).");
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Draft)]
    [DataRow(ChangeRequestStatus.Submitted)]
    [DataRow(ChangeRequestStatus.Rejected)]
    [DataRow(ChangeRequestStatus.Cancelled)]
    public void OnlyAnApprovedRequestIsMarkedAsRun(ChangeRequestStatus status)
    {
        var request = InStatus(status);
        var version = request.Version;

        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => request.MarkRun(version, Guid.NewGuid(), Requester, approvals: 1, isProduction: false, At)));
        Assert.AreEqual($"{status}|{version}", $"{request.Status}|{request.Version}");
    }

    [TestMethod]
    public void MarkingRunRecordsTheApprovedVersionsFirstAttemptWithWhoAndWhenInUtc()
    {
        var request = Approved();
        var key = Guid.NewGuid();

        var run = request.MarkRun(request.Version, key, Approver, approvals: 1, isProduction: false, At.ToOffset(TimeSpan.FromHours(-3)));

        Assert.AreEqual($"{key}|1|{HashA}|1|{Approver}|{At}|{TimeSpan.Zero}", $"{run.CreationKey}|{run.VersionNumber}|{run.BundleHash}|{run.Attempt}|{run.MarkedByUserId}|{run.MarkedAtUtc}|{run.MarkedAtUtc.Offset}");
        Assert.AreEqual(1, request.LatestVersionRuns);
        Assert.AreSame(run, Assert.ContainsSingle(request.Runs));
    }

    [TestMethod]
    [DataRow(true, 1)]
    [DataRow(true, 0)]
    [DataRow(false, 0)]
    public void AVersionWithFewerApprovalsThanItsEnvironmentNeedsNowIsNotMarkedAsRun(bool isProduction, int approvals)
    {
        var request = Approved();
        var version = request.Version;

        var error = Assert.ThrowsExactly<DomainException>(() => request.MarkRun(version, Guid.NewGuid(), Requester, approvals, isProduction, At));

        Assert.AreEqual($"{ChangeRequestErrorCodes.ApprovalsMissing}|{DomainErrorKind.Rule}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual($"Approved|{version}|0|0", $"{request.Status}|{request.Version}|{request.Runs.Count}|{request.LatestVersionRuns}");
    }

    [TestMethod]
    public void MarkingRunNeedsTheCommandsKeyAndThePerson()
    {
        var request = Approved();
        var version = request.Version;

        var codes = $"{Code(() => request.MarkRun(version, Guid.Empty, Requester, approvals: 1, isProduction: false, At))}|"
            + Code(() => request.MarkRun(version, Guid.NewGuid(), 0, approvals: 1, isProduction: false, At));

        Assert.AreEqual($"{ChangeRequestErrorCodes.CreationKeyRequired}|{ChangeRequestErrorCodes.ReferenceInvalid}", codes);
        Assert.AreEqual($"Approved|{version}", $"{request.Status}|{request.Version}");
    }

    [TestMethod]
    public void TheVersionsStopAtTheirCap()
    {
        var request = NewRequest();
        for (var i = 0; i < ChangeRequest.MaxVersions; i++)
        {
            request.AddVersion(request.Version, Guid.NewGuid(), Requester, HashA, Parameters, At);
        }

        Assert.AreEqual(ChangeRequestErrorCodes.TooManyVersions, Code(() => request.AddVersion(request.Version, Guid.NewGuid(), Requester, HashA, Parameters, At)));
        Assert.AreEqual(ChangeRequest.MaxVersions, request.VersionCount);
    }

    [TestMethod]
    [DataRow("", DisplayName = "Empty")]
    [DataRow("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", DisplayName = "Upper-case hex")]
    [DataRow("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", DisplayName = "63 characters")]
    [DataRow("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", DisplayName = "65 characters")]
    [DataRow("gaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", DisplayName = "Not hex")]
    [DataRow("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n", DisplayName = "Trailing new line")]
    public void ABundleHashThatIsNotLowerCaseSha256HexIsRefused(string hash)
    {
        var request = NewRequest();

        Assert.AreEqual(ChangeRequestErrorCodes.BundleHashInvalid, Code(() => request.AddVersion(0, Guid.NewGuid(), Requester, hash, Parameters, At)));
        Assert.AreEqual("0|0", $"{request.Version}|{request.VersionCount}");
    }

    [TestMethod]
    [DataRow("", DisplayName = "Empty")]
    [DataRow("1account", DisplayName = "Starts with a digit")]
    [DataRow("account-name", DisplayName = "Hyphen")]
    [DataRow("account name", DisplayName = "Space")]
    [DataRow("accountNаme", DisplayName = "Cyrillic a")]
    [DataRow("a1234567890123456789012345678901234567890123456789012345678901234", DisplayName = "65 characters")]
    public void AParameterNameThatIsNotAnIdentifierIsRefused(string name)
    {
        var request = NewRequest();

        Assert.AreEqual(ChangeRequestErrorCodes.ParameterInvalid, Code(() => request.AddVersion(0, Guid.NewGuid(), Requester, HashA, [new ParameterSource(name, ParameterProvenance.Person)], At)));
    }

    [TestMethod]
    public void AParameterGivenTwiceOrAnUnknownProvenanceOrTooManyParametersAreRefused()
    {
        var request = NewRequest();
        ParameterSource[] repeated = [new("skuName", ParameterProvenance.Person), new("skuName", ParameterProvenance.Person)];
        ParameterSource[] unknown = [new("skuName", (ParameterProvenance)99)];
        var tooMany = Enumerable.Range(0, ChangeRequestParameter.MaxCount + 1).Select(i => new ParameterSource($"p{i}", ParameterProvenance.Person)).ToArray();

        var codes = new[]
        {
            Code(() => request.AddVersion(0, Guid.NewGuid(), Requester, HashA, repeated, At)),
            Code(() => request.AddVersion(0, Guid.NewGuid(), Requester, HashA, unknown, At)),
            Code(() => request.AddVersion(0, Guid.NewGuid(), Requester, HashA, tooMany, At)),
        };

        Assert.IsTrue(codes.All(code => code == ChangeRequestErrorCodes.ParameterInvalid), string.Join(", ", codes));
        Assert.AreEqual(0, request.VersionCount);
    }

    [TestMethod]
    public void EveryInsertNeedsACreationKey()
    {
        var submitted = Submitted();

        var codes = new[]
        {
            Code(() => ChangeRequest.Create(Guid.Empty, SavedProject(1, "payments"), 2, "storage", "data01", Requester)),
            Code(() => NewRequest().AddVersion(0, Guid.Empty, Requester, HashA, Parameters, At)),
            Code(() => submitted.Approve(submitted.Version, Guid.Empty, Approver, HashA, isProduction: false, At)),
            Code(() => submitted.Reject(submitted.Version, Guid.Empty, Approver, HashA, isProduction: false, At)),
        };

        Assert.IsTrue(codes.All(code => code == ChangeRequestErrorCodes.CreationKeyRequired), string.Join(", ", codes));
    }

    [TestMethod]
    [DataRow(0, 2, Requester, DisplayName = "No project")]
    [DataRow(1, 0, Requester, DisplayName = "No environment")]
    [DataRow(1, 2, 0, DisplayName = "No requester")]
    public void ARequestNeedsAProjectAnEnvironmentAndARequester(int projectId, int environmentId, int requesterUserId) =>
        Assert.AreEqual(ChangeRequestErrorCodes.ReferenceInvalid, Code(() => ChangeRequest.Create(Guid.NewGuid(), SavedProject(projectId, "payments"), environmentId, "storage", "data01", requesterUserId)));

    [TestMethod]
    public void ANewRequestIsADraftOfTheStackItNamesFromItsEnvironmentKeyedIgnoringCase()
    {
        var key = Guid.NewGuid();

        var request = ChangeRequest.Create(key, SavedProject(1, "payments"), environmentId: 2, blueprintKey: "storage", instanceName: "Data01", Requester);

        Assert.AreEqual(
            $"{key}|1|2|stack-payments.e2.storage.Data01|STACK-PAYMENTS.E2.STORAGE.DATA01|{Requester}|Draft|0|",
            $"{request.CreationKey}|{request.ProjectId}|{request.EnvironmentId}|{request.StackName}|{request.StackKey}|{request.RequesterUserId}|{request.Status}|{request.VersionCount}|{request.LatestBundleHash}");
        Assert.AreEqual(StackName.For("payments", 2, "storage", "Data01").Value, request.StackName);
    }

    // The project and the key come from one row: a caller can't name one project's stack under another project.
    [TestMethod]
    public void ARequestTakesItsProjectAndTheStacksProjectSegmentFromTheSameProject()
    {
        var billing = SavedProject(5, "billing");

        var request = ChangeRequest.Create(Guid.NewGuid(), billing, environmentId: 2, blueprintKey: "storage", instanceName: "data01", Requester);

        Assert.AreEqual("5|stack-billing.e2.storage.data01", $"{request.ProjectId}|{request.StackName}");
        Assert.AreEqual(ChangeRequestErrorCodes.ReferenceInvalid, Code(() => ChangeRequest.Create(Guid.NewGuid(), Project.Create(Guid.NewGuid(), "billing", "Billing"), 2, "storage", "data01", Requester)),
            "A project that was never saved has no id to bind the request to.");
    }

    [TestMethod]
    [DataRow("storage", "data.01", DisplayName = "Dot in the instance")]
    [DataRow("storage-", "data01", DisplayName = "Trailing hyphen in the blueprint key")]
    [DataRow("storage", "data 01", DisplayName = "Space in the instance")]
    public void ARequestForAStackThatCannotBeNamedIsRefused(string blueprintKey, string instanceName) =>
        Assert.AreEqual(DeploymentErrorCodes.StackNameInvalid, Code(() => ChangeRequest.Create(Guid.NewGuid(), SavedProject(1, "payments"), 2, blueprintKey, instanceName, Requester)));

    private static ChangeRequest NewRequest() => ChangeRequest.Create(Guid.NewGuid(), SavedProject(1, "payments"), 2, "storage", "data01", Requester);

    private static Project SavedProject(int projectId, string key)
    {
        var project = Project.Create(Guid.NewGuid(), key, key);
        typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.Id))!.SetValue(project, projectId);
        return project;
    }

    private static ChangeRequest Submitted()
    {
        var request = NewRequest();
        request.AddVersion(0, Guid.NewGuid(), Requester, HashA, Parameters, At);
        request.Submit(1);
        return request;
    }

    private static ChangeRequest Approved()
    {
        var request = Submitted();
        request.Approve(request.Version, Guid.NewGuid(), Approver, HashA, isProduction: false, At);
        return request;
    }

    private static ChangeRequest InStatus(ChangeRequestStatus status)
    {
        switch (status)
        {
            case ChangeRequestStatus.Draft:
                var draft = NewRequest();
                draft.AddVersion(0, Guid.NewGuid(), Requester, HashA, Parameters, At);
                return draft;
            case ChangeRequestStatus.Submitted:
                return Submitted();
            case ChangeRequestStatus.Approved:
                return Approved();
            case ChangeRequestStatus.Rejected:
                var rejected = Submitted();
                rejected.Reject(rejected.Version, Guid.NewGuid(), Approver, HashA, isProduction: false, At);
                return rejected;
            case ChangeRequestStatus.Cancelled:
                var cancelled = Submitted();
                cancelled.Cancel(cancelled.Version);
                return cancelled;
            case ChangeRequestStatus.Run:
                var run = Approved();
                run.MarkRun(run.Version, Guid.NewGuid(), Requester, approvals: 1, isProduction: false, At);
                return run;
            case ChangeRequestStatus.Verified:
                var verified = InStatus(ChangeRequestStatus.Run);
                verified.MarkVerified(verified.Version);
                return verified;
            case ChangeRequestStatus.Failed:
                var failed = InStatus(ChangeRequestStatus.Run);
                failed.MarkFailed(failed.Version);
                return failed;
            default:
                throw new ArgumentOutOfRangeException(nameof(status), status, "No path reaches it yet.");
        }
    }

    private static string Code(Action action) => Assert.ThrowsExactly<DomainException>(action).Code;
}
