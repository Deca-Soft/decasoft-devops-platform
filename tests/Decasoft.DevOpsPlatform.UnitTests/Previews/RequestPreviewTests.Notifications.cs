using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Previews;

// A preview's end tells its requester: succeeded, failed, or not finished because it expired before any pass finished it.
public sealed partial class RequestPreviewTests
{
    [TestMethod]
    public async Task EachRecordedResultNotifiesTheRequesterInItsOwnCommitAndTellsTheirBell()
    {
        var succeeded = new Setup();
        var failed = new Setup();
        failed.Preview.Answer = _ => throw new PreviewFailedException(PreviewFailureCodes.AzureError, azureErrorCode: "InvalidTemplateDeployment");
        var succeededRun = await succeeded.QueueAsync();
        var failedRun = await failed.QueueAsync();

        await succeeded.RunPassAsync(TestContext.CancellationToken);
        await failed.RunPassAsync(TestContext.CancellationToken);

        Assert.AreEqual($"{Requester}|{NotificationType.PreviewSucceeded}|{DeploymentFixture.RequestId}|{NotificationSource.PreviewRun}|{succeededRun}", Row(succeeded));
        Assert.AreEqual($"{Requester}|{NotificationType.PreviewFailed}|{DeploymentFixture.RequestId}|{NotificationSource.PreviewRun}|{failedRun}", Row(failed));
        Assert.AreEqual(Requester, Assert.ContainsSingle(Assert.ContainsSingle(succeeded.Events.NotifiedRecipients)));
        Assert.AreEqual(Requester, Assert.ContainsSingle(Assert.ContainsSingle(failed.Events.NotifiedRecipients)));
    }

    [TestMethod]
    public async Task AResultRecordedAgainAfterALostCommitNotifiesOnce()
    {
        var setup = new Setup();
        var previewRunId = await setup.QueueAsync();
        var claimed = (await setup.Runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken))!;

        await setup.Runs.FailAsync(previewRunId, claimed.Version, PreviewFailureCodes.Error, azureErrorCode: null, TestContext.CancellationToken);
        await setup.Runs.FailAsync(previewRunId, claimed.Version, PreviewFailureCodes.Error, azureErrorCode: null, TestContext.CancellationToken);

        Assert.ContainsSingle(setup.Store.Notifications);
        Assert.ContainsSingle(setup.Events.NotifiedRecipients, "The repeat found the run finished and told nobody again.");
    }

    [TestMethod]
    public async Task ARunThatExpiredBeforeTheJobTookItNotifiesItsRequesterAndTellsItsRequestPage()
    {
        var setup = new Setup();
        var expired = await setup.QueueAsync();
        setup.Time.Advance(PreviewRun.Timeout);

        await setup.RunPassAsync(TestContext.CancellationToken);

        Assert.AreEqual($"{Requester}|{NotificationType.PreviewNotFinished}|{DeploymentFixture.RequestId}|{NotificationSource.PreviewRun}|{expired}", Row(setup));
        Assert.AreEqual(
            new Application.Requests.RequestEvent(Application.Requests.RequestEventKind.PreviewFinished, DeploymentFixture.RequestId, Version: null, RequesterUserId: null),
            Assert.ContainsSingle(setup.Events.Published));
        Assert.AreEqual(Requester, Assert.ContainsSingle(Assert.ContainsSingle(setup.Events.NotifiedRecipients)));
    }

    [TestMethod]
    public async Task AnExpiredRunFinishedByQueueingItsVersionAgainNotifiesItsRequesterAndTellsItsRequestPage()
    {
        var setup = new Setup();
        var expired = await setup.QueueAsync();
        setup.Time.Advance(PreviewRun.Timeout);

        await setup.QueueAsync();

        Assert.AreEqual($"{Requester}|{NotificationType.PreviewNotFinished}|{DeploymentFixture.RequestId}|{NotificationSource.PreviewRun}|{expired}", Row(setup));
        Assert.AreEqual(
            new Application.Requests.RequestEvent(Application.Requests.RequestEventKind.PreviewFinished, DeploymentFixture.RequestId, Version: null, RequesterUserId: null),
            Assert.ContainsSingle(setup.Events.Published));
        Assert.AreEqual(Requester, Assert.ContainsSingle(Assert.ContainsSingle(setup.Events.NotifiedRecipients)));
    }

    [TestMethod]
    public async Task AQueueThatFailsAfterFinishingAnExpiredRunKeepsNeitherTheFinishNorItsNotification()
    {
        var setup = new Setup();
        await setup.QueueAsync();
        setup.Time.Advance(PreviewRun.Timeout);
        setup.Store.FailNextCommit = true;

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => setup.QueueAsync());

        Assert.IsEmpty(setup.Store.Notifications);
        Assert.IsEmpty(setup.Events.Published);
        Assert.IsEmpty(setup.Events.NotifiedRecipients);
        Assert.AreEqual(PreviewRunStatus.Queued, setup.Store.Runs.Single().Status, "The expired run's finish rolled back with it.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AResultWhoseCommitAnswerWasLostTellsTheRequestersBellWhenItIsRecordedAgain(bool recipientsReadFailsAfterCommit)
    {
        var setup = new Setup();
        var previewRunId = await setup.QueueAsync();
        var claimed = (await setup.Runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken))!;
        setup.Store.LoseNextCommitAnswer = true;
        setup.Store.RecipientsReadFailsOutsideTransactions = FailureIf(recipientsReadFailsAfterCommit);

        await setup.Runs.FailAsync(previewRunId, claimed.Version, PreviewFailureCodes.Error, azureErrorCode: null, TestContext.CancellationToken);

        Assert.AreEqual($"{Requester}|{NotificationType.PreviewFailed}|{DeploymentFixture.RequestId}|{NotificationSource.PreviewRun}|{previewRunId}", Row(setup));
        Assert.AreEqual(Requester, Assert.ContainsSingle(Assert.ContainsSingle(setup.Events.NotifiedRecipients)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnExpiryFinishedByAClaimWhoseCommitAnswerWasLostIsPublishedWhenTheClaimRunsAgain(bool recipientsReadFailsAfterCommit)
    {
        var setup = new Setup();
        var expired = await setup.QueueAsync();
        setup.Time.Advance(PreviewRun.Timeout);
        setup.Store.LoseNextCommitAnswer = true;
        setup.Store.RecipientsReadFailsOutsideTransactions = FailureIf(recipientsReadFailsAfterCommit);

        await setup.Runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken);

        Assert.AreEqual($"{Requester}|{NotificationType.PreviewNotFinished}|{DeploymentFixture.RequestId}|{NotificationSource.PreviewRun}|{expired}", Row(setup));
        Assert.AreEqual(
            new Application.Requests.RequestEvent(Application.Requests.RequestEventKind.PreviewFinished, DeploymentFixture.RequestId, Version: null, RequesterUserId: null),
            Assert.ContainsSingle(setup.Events.Published));
        Assert.AreEqual(Requester, Assert.ContainsSingle(Assert.ContainsSingle(setup.Events.NotifiedRecipients)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnExpiryFinishedByAQueueWhoseCommitAnswerWasLostIsPublishedWhenTheQueueRunsAgain(bool recipientsReadFailsAfterCommit)
    {
        var setup = new Setup();
        var expired = await setup.QueueAsync();
        setup.Time.Advance(PreviewRun.Timeout);
        setup.Store.LoseNextCommitAnswer = true;
        setup.Store.RecipientsReadFailsOutsideTransactions = FailureIf(recipientsReadFailsAfterCommit);

        await setup.QueueAsync();

        Assert.AreEqual($"{Requester}|{NotificationType.PreviewNotFinished}|{DeploymentFixture.RequestId}|{NotificationSource.PreviewRun}|{expired}", Row(setup));
        Assert.AreEqual(
            new Application.Requests.RequestEvent(Application.Requests.RequestEventKind.PreviewFinished, DeploymentFixture.RequestId, Version: null, RequesterUserId: null),
            Assert.ContainsSingle(setup.Events.Published));
        Assert.AreEqual(Requester, Assert.ContainsSingle(Assert.ContainsSingle(setup.Events.NotifiedRecipients)));
    }

    private static TimeoutException? FailureIf(bool fails) => fails ? new TimeoutException("The server went away.") : null;

    private static string Row(Setup setup)
    {
        var notification = Assert.ContainsSingle(setup.Store.Notifications);
        return $"{notification.RecipientUserId}|{notification.Type}|{notification.ChangeRequestId}|{notification.SourceKind}|{notification.SourceId}";
    }
}
