using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// Production's two approvals (docs/08-review X2, Sebs on DOP-100) and the exits from Run.
[TestClass]
public sealed class ChangeRequestApprovalRuleTests
{
    private const int Requester = 7;
    private const int FirstApprover = 9;
    private const int SecondApprover = 10;
    private static readonly string HashA = new('a', 64);
    private static readonly string HashB = new('b', 64);
    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly ParameterSource[] Parameters = [new("accountName", ParameterProvenance.Person)];

    [TestMethod]
    public void InProductionTheFirstApprovalWaitsAndASecondApproverApproves()
    {
        var request = Submitted();

        var first = request.Approve(request.Version, Guid.NewGuid(), FirstApprover, HashA, isProduction: true, At);
        var afterFirst = $"{request.Status}|{request.FirstApproverUserId}";
        var second = request.Approve(request.Version, Guid.NewGuid(), SecondApprover, HashA, isProduction: true, At);

        Assert.AreEqual($"Submitted|{FirstApprover}", afterFirst);
        Assert.AreEqual("Approved|", $"{request.Status}|{request.FirstApproverUserId}");
        Assert.AreEqual("True|True", $"{first.ProductionRuleApplied}|{second.ProductionRuleApplied}");
        Assert.HasCount(2, request.Decisions);
    }

    [TestMethod]
    public void OutsideProductionOneApprovalApprovesAndTheDecisionSaysTheRuleDidNotApply()
    {
        var request = Submitted();

        var decision = request.Approve(request.Version, Guid.NewGuid(), FirstApprover, HashA, isProduction: false, At);

        Assert.AreEqual("Approved|False", $"{request.Status}|{decision.ProductionRuleApplied}");
    }

    [TestMethod]
    public void TheFirstApproverCanNotGiveTheSecondApproval()
    {
        var request = Submitted();
        request.Approve(request.Version, Guid.NewGuid(), FirstApprover, HashA, isProduction: true, At);
        var version = request.Version;

        var again = Assert.ThrowsExactly<DomainException>(() => request.Approve(version, Guid.NewGuid(), FirstApprover, HashA, isProduction: true, At));
        var reject = Assert.ThrowsExactly<DomainException>(() => request.Reject(version, Guid.NewGuid(), FirstApprover, HashA, isProduction: true, At));

        Assert.AreEqual($"{ChangeRequestErrorCodes.ApproverAlreadyDecided}|{DomainErrorKind.Forbidden}", $"{again.Code}|{again.Kind}");
        Assert.AreEqual(ChangeRequestErrorCodes.ApproverAlreadyDecided, reject.Code);
        Assert.AreEqual($"Submitted|{version}|1", $"{request.Status}|{request.Version}|{request.Decisions.Count}");
    }

    [TestMethod]
    public void TheRequesterCanGiveNeitherProductionApprovalEvenAfterAnotherApproverGaveTheFirst()
    {
        var request = Submitted();
        request.Approve(request.Version, Guid.NewGuid(), FirstApprover, HashA, isProduction: true, At);

        var error = Assert.ThrowsExactly<DomainException>(() => request.Approve(request.Version, Guid.NewGuid(), Requester, HashA, isProduction: true, At));

        Assert.AreEqual(ChangeRequestErrorCodes.ApproverIsRequester, error.Code);
        Assert.AreEqual(ChangeRequestStatus.Submitted, request.Status);
    }

    [TestMethod]
    public void AnApprovalOfAnOlderVersionDoesNotCountTowardsTheNewOne()
    {
        var request = Submitted();
        request.Approve(request.Version, Guid.NewGuid(), FirstApprover, HashA, isProduction: true, At);
        request.AddVersion(request.Version, Guid.NewGuid(), Requester, HashB, Parameters, At);
        request.Submit(request.Version);

        var stale = Assert.ThrowsExactly<DomainException>(() => request.Approve(request.Version, Guid.NewGuid(), SecondApprover, HashA, isProduction: true, At));
        request.Approve(request.Version, Guid.NewGuid(), SecondApprover, HashB, isProduction: true, At);

        Assert.AreEqual($"{ChangeRequestErrorCodes.BundleChanged}|{DomainErrorKind.Conflict}", $"{stale.Code}|{stale.Kind}");
        Assert.AreEqual($"Submitted|{SecondApprover}", $"{request.Status}|{request.FirstApproverUserId}", "The first approval was on the older version.");
    }

    [TestMethod]
    public void AProductionRequestRejectedByTheSecondApproverIsRejected()
    {
        var request = Submitted();
        request.Approve(request.Version, Guid.NewGuid(), FirstApprover, HashA, isProduction: true, At);

        var decision = request.Reject(request.Version, Guid.NewGuid(), SecondApprover, HashA, isProduction: true, At);

        Assert.AreEqual("Rejected||True", $"{request.Status}|{request.FirstApproverUserId}|{decision.ProductionRuleApplied}");
    }

    [TestMethod]
    public void CancellingARequestThatWaitsForItsSecondApprovalClearsTheFirst()
    {
        var request = Submitted();
        request.Approve(request.Version, Guid.NewGuid(), FirstApprover, HashA, isProduction: true, At);

        request.Cancel(request.Version);

        Assert.AreEqual("Cancelled|", $"{request.Status}|{request.FirstApproverUserId}");
    }

    [TestMethod]
    public void ARunRequestIsVerifiedOrFailedAndEachRaisesTheVersion()
    {
        var verified = Run();
        var failed = Run();
        var before = verified.Version;

        verified.MarkVerified(verified.Version);
        failed.MarkFailed(failed.Version);

        Assert.AreEqual($"Verified|{before + 1}|Failed|{before + 1}", $"{verified.Status}|{verified.Version}|{failed.Status}|{failed.Version}");
        Assert.DoesNotContain(ChangeRequestStatus.Verified, ChangeRequest.OpenStatuses, "A verified request frees its stack.");
        Assert.DoesNotContain(ChangeRequestStatus.Failed, ChangeRequest.OpenStatuses, "A failed run frees its stack: the fix is a new request.");
    }

    [TestMethod]
    public void OnlyARunRequestIsVerifiedOrFailedAndAStaleVersionIsRefused()
    {
        var approved = Submitted();
        approved.Approve(approved.Version, Guid.NewGuid(), FirstApprover, HashA, isProduction: false, At);
        var run = Run();

        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => approved.MarkVerified(approved.Version)));
        Assert.AreEqual(ChangeRequestErrorCodes.NotAllowedInStatus, Code(() => approved.MarkFailed(approved.Version)));
        Assert.AreEqual(ChangeRequestErrorCodes.VersionConflict, Code(() => run.MarkVerified(run.Version - 1)));
        Assert.AreEqual(ChangeRequestErrorCodes.VersionConflict, Code(() => run.MarkFailed(run.Version - 1)));
        Assert.AreEqual("Approved|Run", $"{approved.Status}|{run.Status}");
    }

    private static ChangeRequest Submitted()
    {
        var project = Project.Create(Guid.NewGuid(), "payments", "Payments");
        typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.Id))!.SetValue(project, 1);
        var request = ChangeRequest.Create(Guid.NewGuid(), project, 2, "storage", "data01", Requester);
        request.AddVersion(request.Version, Guid.NewGuid(), Requester, HashA, Parameters, At);
        request.Submit(request.Version);
        return request;
    }

    private static ChangeRequest Run()
    {
        var request = Submitted();
        request.Approve(request.Version, Guid.NewGuid(), FirstApprover, HashA, isProduction: false, At);
        request.MarkRun(request.Version);
        return request;
    }

    private static string Code(Action action) => Assert.ThrowsExactly<DomainException>(action).Code;
}
