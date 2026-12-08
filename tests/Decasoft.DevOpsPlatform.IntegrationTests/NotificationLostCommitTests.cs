using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task ASubmissionWhoseCommitAnswerWasLostNotifiesEachApproverOnceAndNamesThemWhenItRunsAgain()
    {
        await SignInRolesAsync();
        var requestId = await CreateAsync(Guid.NewGuid());
        await AddVersionAsync(requestId, Guid.NewGuid());
        await SucceededPreviewAsync(requestId);
        var command = new ChangeRequestStepCommand(Guid.NewGuid(), requestId, await VersionOfAsync(requestId));
        var (changes, heard) = Listen();

        _commits.LoseNextAnswer();
        await DraftsAsync(_requesterId, s => s.SubmitAsync(command, TestContext.CancellationToken));

        var entry = (await LedgerAsync()).Single(e => e.CreationKey == command.CommandKey);
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual(
            string.Join(';', new[] { _approverId, _secondApproverId, _adminId }.Select(id => $"{id} {NotificationType.ApprovalNeeded} {requestId} {NotificationSource.AuditEntry} {entry.Id}")),
            await NotificationRowsAsync());
        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, await VersionOfAsync(requestId), _requesterId), Assert.ContainsSingle(changes));
        CollectionAssert.AreEqual(new[] { _approverId, _secondApproverId, _adminId }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task AnApprovalWhoseCommitAnswerWasLostNotifiesTheRequesterOnceAndNamesEveryoneItTellsWhenItRunsAgain()
    {
        await SignInRolesAsync();
        var requestId = await SubmittedAsync();
        var key = Guid.NewGuid();
        var (changes, heard) = Listen();

        _commits.LoseNextAnswer();
        await DecideAsync(_approverId, requestId, key, approve: true);

        var entry = (await LedgerAsync()).Single(e => e.CreationKey == key);
        var approved = await InScopeAsync<PlatformDbContext, List<string>>(async db => (await db.Set<Notification>().Where(n => n.Type == NotificationType.Approved).ToListAsync(TestContext.CancellationToken))
            .ConvertAll(n => $"{n.RecipientUserId} {n.ChangeRequestId} {n.SourceKind} {n.SourceId}"));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{_requesterId} {requestId} {NotificationSource.AuditEntry} {entry.Id}", string.Join(';', approved));
        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, await VersionOfAsync(requestId), _requesterId), Assert.ContainsSingle(changes));
        CollectionAssert.AreEquivalent(new[] { _requesterId, _approverId, _secondApproverId, _adminId }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task ANewVersionWhoseCommitAnswerWasLostIsAddedOnceAndTellsEveryoneTheRequestAskedToDecideWhenItRunsAgain()
    {
        await SignInRolesAsync();
        var requestId = await SubmittedAsync();
        var key = Guid.NewGuid();
        var (changes, heard) = Listen();

        _commits.LoseNextAnswer();
        var number = await AddVersionAsync(requestId, key);

        var detail = await DetailAsync(requestId);
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"2|{ChangeRequestStatus.Draft}|2", $"{number}|{detail.Summary.Status}|{detail.Versions.Count}");
        Assert.AreEqual(1, (await LedgerAsync()).Count(e => e.CreationKey == key));
        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, detail.Summary.Version, _requesterId), Assert.ContainsSingle(changes));
        CollectionAssert.AreEquivalent(new[] { _approverId, _secondApproverId, _adminId }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task AMarkAllReadWhoseAnswerWasLostIsRunAgainKeepsEachFirstReadTimeAndTellsTheReadersOtherBells()
    {
        var requestId = await CreateAsync(Guid.NewGuid());
        await AddNotificationsAsync(
            Notification.Create(_requesterId, NotificationType.PreviewFailed, requestId, NotificationSource.PreviewRun, 1, At),
            Notification.Create(_requesterId, NotificationType.PreviewSucceeded, requestId, NotificationSource.PreviewRun, 2, At),
            Notification.Create(_requesterId, NotificationType.PreviewSucceeded, requestId, NotificationSource.PreviewRun, 3, At),
            Notification.Create(_approverId, NotificationType.PreviewSucceeded, requestId, NotificationSource.PreviewRun, 3, At));
        var ids = await InScopeAsync<PlatformDbContext, List<int>>(db => db.Set<Notification>().OrderBy(n => n.Id).Select(n => n.Id).ToListAsync(TestContext.CancellationToken));
        var firstRead = _time.GetUtcNow();
        await InboxAsync(_requesterId, [AppRoles.Requester], async s => { await s.MarkReadAsync(ids[0], TestContext.CancellationToken); return 0; });
        _time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromTicks(1_234_567));
        var (_, heard) = Listen();

        _commits.LoseNextAnswer(CommandSource.ExecuteUpdate);
        await InboxAsync(_requesterId, [AppRoles.Requester], async s => { await s.MarkAllReadAsync(ids[1], TestContext.CancellationToken); return 0; });

        var readAt = await InScopeAsync<PlatformDbContext, List<DateTimeOffset?>>(db => db.Set<Notification>().OrderBy(n => n.Id).Select(n => n.ReadAtUtc).ToListAsync(TestContext.CancellationToken));
        Assert.AreEqual(1, _commits.Lost);
        CollectionAssert.AreEqual(new DateTimeOffset?[] { firstRead, _time.GetUtcNow(), null, null }, readAt);
        CollectionAssert.AreEqual(new[] { _requesterId }, Assert.ContainsSingle(heard).ToArray(), "The statement run again counts the row its first run marked, to the tick.");
    }

    [TestMethod]
    public async Task ACleanupBatchWhoseAnswerWasLostIsRunAgainOnItsOwnRowsAndLeavesTheNextBatch()
    {
        var requestId = await CreateAsync(Guid.NewGuid());
        var expired = _time.GetUtcNow() - TimeSpan.FromDays(200);
        await AddNotificationsAsync([.. Enumerable.Range(1, 5).Select(sourceId =>
            Notification.Create(_requesterId, NotificationType.PreviewFailed, requestId, NotificationSource.PreviewRun, sourceId, expired))]);

        _commits.LoseNextAnswer(CommandSource.ExecuteDelete);
        var deleted = await InScopeAsync<NotificationRetention, int>(r => r.DeleteBatchAsync(2, TestContext.CancellationToken));

        var left = await InScopeAsync<PlatformDbContext, List<int>>(db => db.Set<Notification>().OrderBy(n => n.Id).Select(n => n.SourceId).ToListAsync(TestContext.CancellationToken));
        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual("3,4,5", string.Join(',', left), "The retried delete re-checks the first batch's rows instead of taking the next two.");
        Assert.AreEqual(0, deleted, "The first attempt deleted them; the retried statement found nothing more.");
    }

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
