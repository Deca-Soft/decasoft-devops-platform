using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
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
        request.Approve(request.Version, Guid.NewGuid(), Approver, HashA, At);
        seen.Add($"Approve {request.Version}");
        request.AddVersion(request.Version, Guid.NewGuid(), Requester, HashB, Parameters, At);
        seen.Add($"AddVersion {request.Version}");
        request.Submit(request.Version);
        seen.Add($"Submit {request.Version}");
        request.Reject(request.Version, Guid.NewGuid(), Approver, HashB, At);
        seen.Add($"Reject {request.Version}");

        var cancelled = NewRequest();
        cancelled.Cancel(cancelled.Version);
        seen.Add($"Cancel {cancelled.Version}");

        Assert.AreEqual("Create 0;AddVersion 1;Submit 2;Approve 3;AddVersion 4;Submit 5;Reject 6;Cancel 1", string.Join(';', seen));
    }

    [TestMethod]
    public void EveryMethodRefusesAStaleVersionAndChangesNothing()
    {
        var draft = NewRequest();
        draft.AddVersion(0, Guid.NewGuid(), Requester, HashA, Parameters, At);
        var submitted = Submitted();

        var codes = new[]
        {
            Code(() => draft.AddVersion(0, Guid.NewGuid(), Requester, HashB, Parameters, At)),
            Code(() => draft.Submit(0)),
            Code(() => draft.Cancel(0)),
            Code(() => submitted.Approve(1, Guid.NewGuid(), Approver, HashA, At)),
            Code(() => submitted.Reject(1, Guid.NewGuid(), Approver, HashA, At)),
        };

        Assert.IsTrue(codes.All(code => code == ChangeRequestErrorCodes.VersionConflict), string.Join(", ", codes));
        Assert.AreEqual("Draft|1|1|Submitted|2|0", $"{draft.Status}|{draft.Version}|{draft.VersionCount}|{submitted.Status}|{submitted.Version}|{submitted.Decisions.Count}");
    }

    [TestMethod]
    public void TheRequesterCanNeitherApproveNorRejectTheirOwnRequest()
    {
        var request = Submitted();

        var approve = Assert.ThrowsExactly<DomainException>(() => request.Approve(request.Version, Guid.NewGuid(), Requester, HashA, At));
        var reject = Assert.ThrowsExactly<DomainException>(() => request.Reject(request.Version, Guid.NewGuid(), Requester, HashA, At));

        Assert.AreEqual($"{ChangeRequestErrorCodes.ApproverIsRequester}|{DomainErrorKind.Forbidden}", $"{approve.Code}|{approve.Kind}");
        Assert.AreEqual(ChangeRequestErrorCodes.ApproverIsRequester, reject.Code);
        Assert.AreEqual("Submitted|2|0", $"{request.Status}|{request.Version}|{request.Decisions.Count}");
    }

    [TestMethod]
    public void ADecisionOnABundleOtherThanTheLatestIsRefused()
    {
        var request = Submitted();

        var approve = Assert.ThrowsExactly<DomainException>(() => request.Approve(request.Version, Guid.NewGuid(), Approver, HashB, At));
        var reject = Assert.ThrowsExactly<DomainException>(() => request.Reject(request.Version, Guid.NewGuid(), Approver, HashB, At));

        Assert.AreEqual($"{ChangeRequestErrorCodes.BundleChanged}|{ChangeRequestErrorCodes.BundleChanged}", $"{approve.Code}|{reject.Code}");
        Assert.AreEqual(ChangeRequestStatus.Submitted, request.Status);
    }

    [TestMethod]
    public void ADecisionRecordsTheVersionItsBundleAndTheRequester()
    {
        var request = Submitted();
        var key = Guid.NewGuid();

        var decision = request.Approve(request.Version, key, Approver, HashA, At.ToOffset(TimeSpan.FromHours(2)));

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
        request.Approve(request.Version, Guid.NewGuid(), Approver, HashA, At);
        var later = At.AddHours(1);

        var second = request.AddVersion(request.Version, Guid.NewGuid(), Requester, HashB, Parameters, later);

        var first = request.Versions.Single(v => v.Number == 1);
        Assert.AreEqual($"{later}|", $"{first.SupersededAtUtc}|{second.SupersededAtUtc}");
        Assert.AreEqual($"Draft|2|{HashB}|1", $"{request.Status}|{request.VersionCount}|{request.LatestBundleHash}|{request.Decisions.Count}");
        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => request.Approve(request.Version, Guid.NewGuid(), Approver, HashB, At)));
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

        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => draft.Approve(draft.Version, Guid.NewGuid(), Approver, HashA, At)));
        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => draft.Reject(draft.Version, Guid.NewGuid(), Approver, HashA, At)));
        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => submitted.Submit(submitted.Version)));
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Rejected)]
    [DataRow(ChangeRequestStatus.Cancelled)]
    public void AClosedRequestRefusesEveryChange(ChangeRequestStatus closed)
    {
        var request = Submitted();
        if (closed == ChangeRequestStatus.Rejected)
        {
            request.Reject(request.Version, Guid.NewGuid(), Approver, HashA, At);
        }
        else
        {
            request.Cancel(request.Version);
        }

        var version = request.Version;
        var codes = new[]
        {
            Code(() => request.AddVersion(version, Guid.NewGuid(), Requester, HashB, Parameters, At)),
            Code(() => request.Submit(version)),
            Code(() => request.Approve(version, Guid.NewGuid(), Approver, HashA, At)),
            Code(() => request.Reject(version, Guid.NewGuid(), Approver, HashA, At)),
            Code(() => request.Cancel(version)),
        };

        Assert.IsTrue(codes.All(code => code == ChangeRequestErrorCodes.NotAllowedInStatus), string.Join(", ", codes));
        Assert.AreEqual($"{closed}|{version}", $"{request.Status}|{request.Version}");
        Assert.DoesNotContain(closed, ChangeRequest.OpenStatuses);
    }

    [TestMethod]
    public void AnApprovedRequestCanStillBeCancelled()
    {
        var request = Submitted();
        request.Approve(request.Version, Guid.NewGuid(), Approver, HashA, At);

        request.Cancel(request.Version);

        Assert.AreEqual(ChangeRequestStatus.Cancelled, request.Status);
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
            Code(() => ChangeRequest.Create(Guid.Empty, 1, 2, Stack(), Requester)),
            Code(() => NewRequest().AddVersion(0, Guid.Empty, Requester, HashA, Parameters, At)),
            Code(() => submitted.Approve(submitted.Version, Guid.Empty, Approver, HashA, At)),
            Code(() => submitted.Reject(submitted.Version, Guid.Empty, Approver, HashA, At)),
        };

        Assert.IsTrue(codes.All(code => code == ChangeRequestErrorCodes.CreationKeyRequired), string.Join(", ", codes));
    }

    [TestMethod]
    [DataRow(0, 2, Requester, DisplayName = "No project")]
    [DataRow(1, 0, Requester, DisplayName = "No environment")]
    [DataRow(1, 2, 0, DisplayName = "No requester")]
    public void ARequestNeedsAProjectAnEnvironmentAndARequester(int projectId, int environmentId, int requesterUserId) =>
        Assert.AreEqual(ChangeRequestErrorCodes.ReferenceInvalid, Code(() => ChangeRequest.Create(Guid.NewGuid(), projectId, environmentId, Stack(), requesterUserId)));

    [TestMethod]
    public void ANewRequestIsADraftOfItsStackKeyedIgnoringCase()
    {
        var key = Guid.NewGuid();

        var request = ChangeRequest.Create(key, projectId: 1, environmentId: 2, StackName.For("payments", 2, "storage", "Data01"), Requester);

        Assert.AreEqual(
            $"{key}|1|2|stack-payments-e2-storage-Data01|STACK-PAYMENTS-E2-STORAGE-DATA01|{Requester}|Draft|0|",
            $"{request.CreationKey}|{request.ProjectId}|{request.EnvironmentId}|{request.StackName}|{request.StackKey}|{request.RequesterUserId}|{request.Status}|{request.VersionCount}|{request.LatestBundleHash}");
    }

    private static ChangeRequest NewRequest() => ChangeRequest.Create(Guid.NewGuid(), projectId: 1, environmentId: 2, Stack(), Requester);

    private static ChangeRequest Submitted()
    {
        var request = NewRequest();
        request.AddVersion(0, Guid.NewGuid(), Requester, HashA, Parameters, At);
        request.Submit(1);
        return request;
    }

    private static StackName Stack() => StackName.For("payments", 2, "storage", "data01");

    private static string Code(Action action) => Assert.ThrowsExactly<DomainException>(action).Code;
}
