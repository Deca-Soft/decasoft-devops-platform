using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Previews;

// What the Home page labels a person's own drafts with (DOP-147): the newest preview of each request's latest version.
public sealed partial class RequestPreviewTests
{
    private const int SecondRequestId = DeploymentFixture.RequestId + 1;
    private const int MissingRequestId = 999;

    [TestMethod]
    public async Task EachOwnRequestReadsTheStatusOfItsLatestVersionsNewestPreview()
    {
        var setup = new Setup();
        setup.AddRequest(SecondRequestId, DeploymentFixture.Inputs(requestId: SecondRequestId));
        setup.Preview.Answer = _ => throw new PreviewFailedException(PreviewFailureCodes.AzureError, azureErrorCode: "InvalidTemplateDeployment");
        await setup.QueueAsync();
        await setup.RunPassAsync(TestContext.CancellationToken);
        await setup.QueueAsync(changeRequestId: SecondRequestId, inputs: DeploymentFixture.Inputs(requestId: SecondRequestId));

        var statuses = await setup.ListLatestOfMineAsync(Requester, AppRoles.Requester, SecondRequestId, DeploymentFixture.RequestId);

        Assert.AreEqual($"{DeploymentFixture.RequestId} v1 {PreviewRunStatus.Failed};{SecondRequestId} v1 {PreviewRunStatus.Queued}", Describe(statuses));
    }

    [TestMethod]
    public async Task APreviewQueuedAgainAfterAFailureIsTheOneRead()
    {
        var setup = new Setup();
        setup.Preview.Answer = _ => throw new PreviewFailedException(PreviewFailureCodes.AzureError, azureErrorCode: "InvalidTemplateDeployment");
        await setup.QueueAsync();
        await setup.RunPassAsync(TestContext.CancellationToken);

        await setup.QueueAsync();
        var statuses = await setup.ListLatestOfMineAsync(Requester, AppRoles.Requester, DeploymentFixture.RequestId);

        Assert.AreEqual($"{DeploymentFixture.RequestId} v1 {PreviewRunStatus.Queued}", Describe(statuses));
    }

    [TestMethod]
    public async Task APreviewStillOpenPastItsTimeoutReadsAsNotFinished()
    {
        var setup = new Setup();
        await setup.QueueAsync();

        setup.Time.Advance(PreviewRun.Timeout);
        var statuses = await setup.ListLatestOfMineAsync(Requester, AppRoles.Requester, DeploymentFixture.RequestId);

        Assert.AreEqual($"{DeploymentFixture.RequestId} v1 {PreviewRunStatus.NotFinished}", Describe(statuses));
    }

    // The failed preview was of version 1: version 2 hasn't been previewed, so nothing about it failed.
    [TestMethod]
    public async Task AFailedPreviewOfAnEarlierVersionSaysNothingAboutTheLatestOne()
    {
        var setup = new Setup();
        setup.Preview.Answer = _ => throw new PreviewFailedException(PreviewFailureCodes.AzureError, azureErrorCode: "InvalidTemplateDeployment");
        await setup.QueueAsync();
        await setup.RunPassAsync(TestContext.CancellationToken);

        setup.Request.AddVersion(setup.Request.Version, Guid.NewGuid(), Requester, new string('c', 64), [new("accountName", ParameterProvenance.Person), new("sku", ParameterProvenance.Person)], At);
        var statuses = await setup.ListLatestOfMineAsync(Requester, AppRoles.Requester, DeploymentFixture.RequestId);

        Assert.IsEmpty(statuses);
    }

    // A stale tab can still preview version 1 after version 2's preview failed: the draft must not read as "Not submitted".
    [TestMethod]
    public async Task APreviewOfAnEarlierVersionQueuedAfterTheLatestOneFailedLeavesTheLatestReadAsFailed()
    {
        var setup = new Setup();
        var latestHash = new string('c', 64);
        setup.Request.AddVersion(setup.Request.Version, Guid.NewGuid(), Requester, latestHash, [new("accountName", ParameterProvenance.Person), new("sku", ParameterProvenance.Person)], At);
        var latest = PreviewRun.Queue(Guid.NewGuid(), DeploymentFixture.RequestId, 2, latestHash, Requester, PreviewDeployment.Write(DeploymentFixture.Inputs(), StackSettings.Default), At);
        latest.Start(latest.Version, Guid.NewGuid(), At);
        latest.Fail(latest.Version, PreviewFailureCodes.AzureError, "InvalidTemplateDeployment", At);
        setup.Store.AddCommitted(latest);

        await setup.QueueAsync();
        var statuses = await setup.ListLatestOfMineAsync(Requester, AppRoles.Requester, DeploymentFixture.RequestId);

        Assert.AreEqual($"{DeploymentFixture.RequestId} v2 {PreviewRunStatus.Failed}", Describe(statuses));
    }

    // Resource IDs aside, a preview's outcome is the requester's: no id the caller names reads another person's.
    [TestMethod]
    public async Task AnotherPersonsRequestAndAMissingOneAreLeftOutAlike()
    {
        var setup = new Setup();
        setup.AddRequest(SecondRequestId, DeploymentFixture.Inputs(requestId: SecondRequestId), requester: OtherRequester);
        await setup.QueueAsync();
        await setup.QueueAsync(user: new PreviewUser(OtherRequester, AppRoles.Requester), changeRequestId: SecondRequestId, inputs: DeploymentFixture.Inputs(requestId: SecondRequestId));

        var requester = await setup.ListLatestOfMineAsync(Requester, AppRoles.Requester, DeploymentFixture.RequestId, SecondRequestId, MissingRequestId);
        var approver = await setup.ListLatestOfMineAsync(Approver, AppRoles.Approver, DeploymentFixture.RequestId, SecondRequestId);

        Assert.AreEqual($"{DeploymentFixture.RequestId} v1 {PreviewRunStatus.Queued}", Describe(requester));
        Assert.IsEmpty(approver, "An approver reads any request's preview on its page, but these are only the caller's own.");
    }

    [TestMethod]
    public async Task ARemovedMemberReadsNothingOfTheirOwnRequestsAnyMore()
    {
        var setup = new Setup();
        await setup.QueueAsync();
        setup.Store.Members.RemoveAll(m => m.MemberObjectId == PreviewUser.ObjectIdOf(Requester));

        var statuses = await setup.ListLatestOfMineAsync(Requester, AppRoles.Requester, DeploymentFixture.RequestId);

        Assert.IsEmpty(statuses);
    }

    [TestMethod]
    public async Task AViewerCanNotReadPreviewStatuses()
    {
        var setup = new Setup();
        await setup.QueueAsync();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.ListLatestOfMineAsync(Requester, AppRoles.Viewer, DeploymentFixture.RequestId));

        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
    }

    [TestMethod]
    public async Task MoreIdsThanAListHoldsAreRefused()
    {
        var setup = new Setup();

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() =>
            setup.ListLatestOfMineAsync(Requester, AppRoles.Requester, [.. Enumerable.Range(1, ChangeRequest.ListMaxCount + 1)]));
    }

    private static string Describe(IReadOnlyList<RequestPreviewStatusDto> statuses) =>
        string.Join(';', statuses.Select(s => $"{s.ChangeRequestId} v{s.VersionNumber} {s.Status}"));
}
