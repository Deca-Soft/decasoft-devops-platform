using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

public sealed partial class PreviewRunPersistenceTests
{
    private readonly LostCommitAnswer _commits = new();

    [TestMethod]
    public async Task AResultCommitsOneNotificationForTheRequesterAndRecordingItAgainAddsNone()
    {
        var previewRunId = await QueueAsync();
        var claimed = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

        await InScopeAsync<PreviewRuns>(runs => runs.FailAsync(claimed!.PreviewRunId, claimed.Version, PreviewFailureCodes.Error, azureErrorCode: null, TestContext.CancellationToken));
        await InScopeAsync<PreviewRuns>(runs => runs.FailAsync(claimed!.PreviewRunId, claimed.Version, PreviewFailureCodes.Error, azureErrorCode: null, TestContext.CancellationToken));

        Assert.AreEqual($"{_requesterId}|{NotificationType.PreviewFailed}|{_requestId}|{NotificationSource.PreviewRun}|{previewRunId}", await OnlyNotificationAsync());
    }

    [TestMethod]
    public async Task ARunTheJobFindsExpiredCommitsItsNotificationWithItsFinish()
    {
        var expired = await QueueAsync();
        _time.Advance(PreviewRun.Timeout);

        await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

        Assert.AreEqual($"{_requesterId}|{NotificationType.PreviewNotFinished}|{_requestId}|{NotificationSource.PreviewRun}|{expired}", await OnlyNotificationAsync());
    }

    [TestMethod]
    public async Task ARunFinishedAsExpiredByQueueingItsVersionAgainCommitsItsNotification()
    {
        var expired = await QueueAsync();
        _time.Advance(PreviewRun.Timeout);

        await QueueAsync();

        Assert.AreEqual($"{_requesterId}|{NotificationType.PreviewNotFinished}|{_requestId}|{NotificationSource.PreviewRun}|{expired}", await OnlyNotificationAsync());
    }

    [TestMethod]
    public async Task AResultWhoseCommitAnswerWasLostIsStoredOnceAndTellsTheRequesterWhenItRunsAgain()
    {
        var previewRunId = await QueueAsync();
        var claimed = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        var (_, heard) = Listen();

        _commits.LoseNextAnswer();
        await InScopeAsync<PreviewRuns>(runs => runs.FailAsync(claimed!.PreviewRunId, claimed.Version, PreviewFailureCodes.Error, azureErrorCode: null, TestContext.CancellationToken));

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{_requesterId}|{NotificationType.PreviewFailed}|{_requestId}|{NotificationSource.PreviewRun}|{previewRunId}", await OnlyNotificationAsync());
        CollectionAssert.AreEqual(new[] { _requesterId }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task AnExpiryFinishedByAClaimWhoseCommitAnswerWasLostTellsTheRequestAndItsRequesterWhenTheClaimRunsAgain()
    {
        var expired = await QueueAsync();
        _time.Advance(PreviewRun.Timeout);
        var (changes, heard) = Listen();

        _commits.LoseNextAnswer();
        await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{_requesterId}|{NotificationType.PreviewNotFinished}|{_requestId}|{NotificationSource.PreviewRun}|{expired}", await OnlyNotificationAsync());
        Assert.AreEqual(new RequestEvent(RequestEventKind.PreviewFinished, _requestId, Version: null, RequesterUserId: null), Assert.ContainsSingle(changes));
        CollectionAssert.AreEqual(new[] { _requesterId }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task AnExpiryFinishedByAQueueWhoseCommitAnswerWasLostTellsTheRequestAndItsRequesterWhenTheQueueRunsAgain()
    {
        var expired = await QueueAsync();
        _time.Advance(PreviewRun.Timeout);
        var (changes, heard) = Listen();

        _commits.LoseNextAnswer();
        await QueueAsync();

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{_requesterId}|{NotificationType.PreviewNotFinished}|{_requestId}|{NotificationSource.PreviewRun}|{expired}", await OnlyNotificationAsync());
        Assert.AreEqual(new RequestEvent(RequestEventKind.PreviewFinished, _requestId, Version: null, RequesterUserId: null), Assert.ContainsSingle(changes));
        CollectionAssert.AreEqual(new[] { _requesterId }, Assert.ContainsSingle(heard).ToArray());
    }

    private Task<string> OnlyNotificationAsync() =>
        InScopeAsync<PlatformDbContext, string>(async db =>
        {
            var n = await db.Set<Notification>().SingleAsync(TestContext.CancellationToken);
            return $"{n.RecipientUserId}|{n.Type}|{n.ChangeRequestId}|{n.SourceKind}|{n.SourceId}";
        });

    private (List<RequestEvent> Changes, List<IReadOnlyList<int>> Heard) Listen()
    {
        var events = _services!.GetRequiredService<IRequestEvents>();
        var changes = new List<RequestEvent>();
        var heard = new List<IReadOnlyList<int>>();
        events.Subscribe(changes.Add);
        events.SubscribeToNotifications(heard.Add);
        return (changes, heard);
    }
}
