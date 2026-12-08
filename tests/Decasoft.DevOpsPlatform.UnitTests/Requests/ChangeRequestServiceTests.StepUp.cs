using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Security;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// DOP-43: an approval needs a step-up verification for that request's bundle; a rejection needs none.
public sealed partial class ChangeRequestServiceTests
{
    [TestMethod]
    public async Task AnApprovalWithoutAVerificationIsRefusedAndNothingIsRecorded()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var auditBefore = setup.Store.Audit.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => ApproveWithStepUpAsync(setup, requestId, proof: null));

        Assert.AreEqual(AuthErrorCodes.StepUpRequired, error.Code);
        Assert.AreEqual($"Submitted|0|{auditBefore}", $"{setup.Request(requestId).Status}|{setup.Request(requestId).Decisions.Count}|{setup.Store.Audit.Count}");
    }

    [TestMethod]
    public async Task AnApprovalVerifiedForItsRequestAndBundleIsRecorded()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var proof = Verified(StepUpSubject.Approval(requestId, setup.Request(requestId).LatestBundleHash!), setup);

        await ApproveWithStepUpAsync(setup, requestId, proof);

        Assert.AreEqual(ChangeRequestStatus.Approved, setup.Request(requestId).Status);
    }

    [TestMethod]
    public async Task AVerificationForAnotherRequestDoesNotApproveThisOne()
    {
        var setup = new Setup();
        var verified = await setup.SubmittedAsync();
        var other = await setup.SubmittedAsync(instanceName: "stbilling02");
        var proof = Verified(StepUpSubject.Approval(verified, setup.Request(verified).LatestBundleHash!), setup);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => ApproveWithStepUpAsync(setup, other, proof));

        Assert.AreEqual(AuthErrorCodes.StepUpRequired, error.Code);
        Assert.AreEqual(ChangeRequestStatus.Submitted, setup.Request(other).Status);
    }

    [TestMethod]
    public async Task ARejectionNeedsNoVerification()
    {
        var setup = new Setup();
        var requestId = await setup.SubmittedAsync();
        var approver = new RequestUser(Approver, AppRoles.Approver);

        await setup.ApprovalsWithStepUp(approver, proof: null).RejectAsync(
            new DecideRequestCommand(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, "Use Standard_ZRS."),
            CancellationToken.None);

        Assert.AreEqual(ChangeRequestStatus.Rejected, setup.Request(requestId).Status);
    }

    private static StepUpProof Verified(StepUpSubject subject, Setup setup) =>
        new(AppAction.ApproveRequest, subject, setup.Time.GetUtcNow().AddMinutes(-1), ["pwd", "mfa"]);

    private static Task ApproveWithStepUpAsync(Setup setup, int requestId, StepUpProof? proof) =>
        setup.ApprovalsWithStepUp(new RequestUser(Approver, AppRoles.Approver), proof).ApproveAsync(
            new DecideRequestCommand(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!),
            CancellationToken.None);
}
