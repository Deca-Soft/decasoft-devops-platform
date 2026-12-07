using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

public sealed partial class PreviewRunPersistenceTests
{
    [TestMethod]
    public async Task AResultCommitsOneNotificationForTheRequesterAndRecordingItAgainAddsNone()
    {
        var previewRunId = await QueueAsync();
        var claimed = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), TestContext.CancellationToken));

        await InScopeAsync<PreviewRuns>(runs => runs.FailAsync(claimed!.PreviewRunId, claimed.Version, PreviewFailureCodes.Error, azureErrorCode: null, TestContext.CancellationToken));
        await InScopeAsync<PreviewRuns>(runs => runs.FailAsync(claimed!.PreviewRunId, claimed.Version, PreviewFailureCodes.Error, azureErrorCode: null, TestContext.CancellationToken));

        Assert.AreEqual($"{_requesterId}|{NotificationType.PreviewFailed}|{_requestId}|{NotificationSource.PreviewRun}|{previewRunId}", await OnlyNotificationAsync());
    }

    [TestMethod]
    public async Task ARunTheJobFindsExpiredCommitsItsNotificationWithItsFinish()
    {
        var expired = await QueueAsync();
        _time.Advance(PreviewRun.Timeout);

        await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), TestContext.CancellationToken));

        Assert.AreEqual($"{_requesterId}|{NotificationType.PreviewFailed}|{_requestId}|{NotificationSource.PreviewRun}|{expired}", await OnlyNotificationAsync());
    }

    [TestMethod]
    public async Task ARunFinishedAsExpiredByQueueingItsVersionAgainCommitsItsNotification()
    {
        var expired = await QueueAsync();
        _time.Advance(PreviewRun.Timeout);

        await QueueAsync();

        Assert.AreEqual($"{_requesterId}|{NotificationType.PreviewFailed}|{_requestId}|{NotificationSource.PreviewRun}|{expired}", await OnlyNotificationAsync());
    }

    private Task<string> OnlyNotificationAsync() =>
        InScopeAsync<PlatformDbContext, string>(async db =>
        {
            var n = await db.Set<Notification>().SingleAsync(TestContext.CancellationToken);
            return $"{n.RecipientUserId}|{n.Type}|{n.ChangeRequestId}|{n.SourceKind}|{n.SourceId}";
        });
}
