using System.Data.Common;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

public sealed partial class ChangeRequestServicePersistenceTests
{
    private readonly FailingInsert _failingInsert = new();

    [TestMethod]
    public async Task ASubmissionCommitsAnApprovalItemForEachDecidingSignInButTheRequesterAndRepeatingItAddsNone()
    {
        await SignInRolesAsync();
        var requestId = await CreateAsync(Guid.NewGuid());
        await AddVersionAsync(requestId, Guid.NewGuid());
        await SucceededPreviewAsync(requestId);
        var command = new ChangeRequestStepCommand(Guid.NewGuid(), requestId, await VersionOfAsync(requestId));

        await DraftsAsync(_requesterId, s => s.SubmitAsync(command, TestContext.CancellationToken));
        await DraftsAsync(_requesterId, s => s.SubmitAsync(command, TestContext.CancellationToken));

        var entry = (await LedgerAsync()).Single(e => e.CreationKey == command.CommandKey);
        Assert.AreEqual(
            string.Join(';', new[] { _approverId, _secondApproverId, _adminId }.Select(id => $"{id} {NotificationType.ApprovalNeeded} {requestId} {NotificationSource.AuditEntry} {entry.Id}")),
            await NotificationRowsAsync());
    }

    [TestMethod]
    public async Task ADecisionRepeatedWithItsKeyAddsNoSecondNotification()
    {
        await SignInRolesAsync();
        var requestId = await SubmittedAsync();
        var detail = await DetailAsync(requestId);
        var command = new DecideRequestCommand(Guid.NewGuid(), requestId, detail.Summary.Version, detail.Versions[^1].BundleHash);

        await ApprovalsAsync(_approverId, s => s.ApproveAsync(command, TestContext.CancellationToken));
        await ApprovalsAsync(_approverId, s => s.ApproveAsync(command, TestContext.CancellationToken));

        Assert.AreEqual(1, await InScopeAsync<PlatformDbContext, int>(db => db.Set<Notification>().CountAsync(n => n.Type == NotificationType.Approved, TestContext.CancellationToken)));
    }

    [TestMethod]
    [DataRow("AuditEntries")]
    [DataRow("Notifications")]
    public async Task AnInsertThatFailsInsideADecisionRollsBackItsAuditEntryItsNotificationsAndTheDecision(string table)
    {
        await SignInRolesAsync();
        var requestId = await SubmittedAsync();
        var auditBefore = await AuditCountAsync();
        var notificationsBefore = await NotificationRowsAsync();
        _failingInsert.Arm(table);

        await Assert.ThrowsAsync<Exception>(() => DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true));

        Assert.IsTrue(_failingInsert.Fired, $"Arranged: the insert into {table} was refused.");
        Assert.AreEqual(auditBefore, await AuditCountAsync());
        Assert.AreEqual(notificationsBefore, await NotificationRowsAsync());
        Assert.AreEqual(ChangeRequestStatus.Submitted, (await DetailAsync(requestId)).Summary.Status);
    }

    [TestMethod]
    public async Task TheDatabaseRefusesASecondNotificationOfOneTypeFromOneSourceToOnePerson()
    {
        var requestId = await CreateAsync(Guid.NewGuid());

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => AddNotificationsAsync(
            Notification.Create(_requesterId, NotificationType.Approved, requestId, NotificationSource.AuditEntry, 1, At),
            Notification.Create(_requesterId, NotificationType.Approved, requestId, NotificationSource.AuditEntry, 1, At)));

        Assert.AreEqual(PersistenceErrorCodes.DuplicateKey, error.Code);
        Assert.AreEqual(0, await InScopeAsync<PlatformDbContext, int>(db => db.Set<Notification>().CountAsync(TestContext.CancellationToken)));
    }

    [TestMethod]
    public async Task TheBellReadsTranslateAndShowOnlyWhatItsReaderMaySee()
    {
        await SignInRolesAsync();
        var requestId = await SubmittedAsync();
        await AddNotificationsAsync(
            Notification.Create(_outsiderId, NotificationType.Approved, requestId, NotificationSource.AuditEntry, 1, At),
            Notification.Create(_requesterId, NotificationType.PreviewSucceeded, requestId, NotificationSource.PreviewRun, 1, At));
        var approverWaiting = await InboxAsync(_approverId, [AppRoles.Approver], s => s.GetBadgeAsync(TestContext.CancellationToken));

        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: false);
        var approverList = await InboxAsync(_approverId, [AppRoles.Approver], s => s.ListAsync(TestContext.CancellationToken));
        var approverBadge = await InboxAsync(_approverId, [AppRoles.Approver], s => s.GetBadgeAsync(TestContext.CancellationToken));
        var requesterList = await InboxAsync(_requesterId, [AppRoles.Requester], s => s.ListAsync(TestContext.CancellationToken));
        var requesterBadge = await InboxAsync(_requesterId, [AppRoles.Requester], s => s.GetBadgeAsync(TestContext.CancellationToken));
        var outsiderList = await InboxAsync(_outsiderId, [AppRoles.Requester], s => s.ListAsync(TestContext.CancellationToken));
        var outsiderBadge = await InboxAsync(_outsiderId, [AppRoles.Requester], s => s.GetBadgeAsync(TestContext.CancellationToken));

        Assert.AreEqual("1|0", $"{approverWaiting.Unread}|{approverBadge.Unread}");
        Assert.AreEqual($"{NotificationType.ApprovalNeeded} {NotificationState.NoLongerNeedsYou}", string.Join(';', approverList.Items.Select(i => $"{i.Type} {i.State}")));
        Assert.AreEqual(
            $"{NotificationType.Rejected} {NotificationState.Unread} Use Standard_ZRS.;{NotificationType.PreviewSucceeded} {NotificationState.Unread} ",
            string.Join(';', requesterList.Items.Select(i => $"{i.Type} {i.State} {i.Reason}")));
        Assert.AreEqual($"{BlueprintTitle} stbilling01", requesterList.Items[0].RequestTitle);
        Assert.AreEqual(2, requesterBadge.Unread);
        Assert.AreEqual("0|0", $"{outsiderList.Items.Count}|{outsiderBadge.Unread}", "The outsider is no member of the request's project.");
    }

    [TestMethod]
    public async Task AResubmissionAndASecondProductionApprovalEachCountOnceForAnApprover()
    {
        await SignInRolesAsync();
        await MakeProductionAsync();
        var requestId = await SubmittedAsync();
        await AddVersionAsync(requestId, Guid.NewGuid());
        await SucceededPreviewAsync(requestId);
        await DraftsAsync(_requesterId, async s => await s.SubmitAsync(new(Guid.NewGuid(), requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken));
        var afterResubmission = await InboxAsync(_secondApproverId, [AppRoles.BackupApprover], s => s.GetBadgeAsync(TestContext.CancellationToken));

        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true);
        var badge = await InboxAsync(_secondApproverId, [AppRoles.BackupApprover], s => s.GetBadgeAsync(TestContext.CancellationToken));
        var list = await InboxAsync(_secondApproverId, [AppRoles.BackupApprover], s => s.ListAsync(TestContext.CancellationToken));

        Assert.AreEqual("1|1", $"{afterResubmission.Unread}|{badge.Unread}");
        Assert.AreEqual(
            $"{NotificationState.Unread};{NotificationState.NoLongerNeedsYou};{NotificationState.NoLongerNeedsYou}",
            string.Join(';', list.Items.Select(i => i.State)));
    }

    [TestMethod]
    public async Task ADecisionTellsTheBellsOfEveryoneTheRequestAskedToDecideAndOfTheDecider()
    {
        await SignInRolesAsync();
        var requestId = await SubmittedAsync();
        var (_, heard) = Listen();

        await DecideAsync(_approverId, requestId, Guid.NewGuid(), approve: true);

        CollectionAssert.AreEquivalent(new[] { _requesterId, _approverId, _secondApproverId, _adminId }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task MarkingReadKeepsTheFirstTimeTouchesOnlyTheReadersItemsAndStopsAtTheNewestShown()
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
        _time.Advance(TimeSpan.FromHours(1));
        await InboxAsync(_requesterId, [AppRoles.Requester], async s => { await s.MarkReadAsync(ids[0], TestContext.CancellationToken); return 0; });
        await InboxAsync(_requesterId, [AppRoles.Requester], async s => { await s.MarkReadAsync(ids[3], TestContext.CancellationToken); return 0; });
        await InboxAsync(_requesterId, [AppRoles.Requester], async s => { await s.MarkAllReadAsync(ids[1], TestContext.CancellationToken); return 0; });

        var readAt = await InScopeAsync<PlatformDbContext, List<DateTimeOffset?>>(db => db.Set<Notification>().OrderBy(n => n.Id).Select(n => n.ReadAtUtc).ToListAsync(TestContext.CancellationToken));
        CollectionAssert.AreEqual(new DateTimeOffset?[] { firstRead, _time.GetUtcNow(), null, null }, readAt);
    }

    [TestMethod]
    public async Task TheCleanupDeletesInBatchesOnlyReadRowsPastThirtyDaysAndUnreadRowsPastNinety()
    {
        var requestId = await CreateAsync(Guid.NewGuid());
        var now = _time.GetUtcNow();
        await AddNotificationsAsync(
            Notification.Create(_requesterId, NotificationType.PreviewFailed, requestId, NotificationSource.PreviewRun, 1, now - TimeSpan.FromDays(91)),
            Notification.Create(_requesterId, NotificationType.PreviewFailed, requestId, NotificationSource.PreviewRun, 2, now - TimeSpan.FromDays(89)),
            Notification.Create(_requesterId, NotificationType.PreviewFailed, requestId, NotificationSource.PreviewRun, 3, now - TimeSpan.FromDays(200)),
            Notification.Create(_requesterId, NotificationType.PreviewFailed, requestId, NotificationSource.PreviewRun, 4, now - TimeSpan.FromDays(200)),
            Notification.Create(_requesterId, NotificationType.PreviewFailed, requestId, NotificationSource.PreviewRun, 5, now - TimeSpan.FromDays(200)));
        await SqlAsync($"UPDATE [Notifications] SET [ReadAtUtc] = '{now.AddDays(-31):O}' WHERE [SourceId] IN (3, 4)");
        await SqlAsync($"UPDATE [Notifications] SET [ReadAtUtc] = '{now.AddDays(-29):O}' WHERE [SourceId] = 5");

        var first = await InScopeAsync<NotificationRetention, int>(r => r.DeleteBatchAsync(2, TestContext.CancellationToken));
        var second = await InScopeAsync<NotificationRetention, int>(r => r.DeleteBatchAsync(2, TestContext.CancellationToken));
        var third = await InScopeAsync<NotificationRetention, int>(r => r.DeleteBatchAsync(2, TestContext.CancellationToken));

        Assert.AreEqual("2|1|0", $"{first}|{second}|{third}");
        Assert.AreEqual("2,5", string.Join(',', await InScopeAsync<PlatformDbContext, List<int>>(db => db.Set<Notification>().OrderBy(n => n.SourceId).Select(n => n.SourceId).ToListAsync(TestContext.CancellationToken))));
    }

    private static string BlueprintTitle => Domain.Blueprints.BlueprintRegistry.StoragePrivate.Title;

    // What each person's last sign-in carried: the requester could also approve, the outsider decides nothing.
    private async Task SignInRolesAsync()
    {
        foreach (var (userId, roles) in new (int, string[])[]
        {
            (_requesterId, [AppRoles.Requester, AppRoles.Approver]),
            (_approverId, [AppRoles.Approver]),
            (_secondApproverId, [AppRoles.BackupApprover]),
            (_adminId, [AppRoles.Admin]),
            (_outsiderId, [AppRoles.Viewer]),
        })
        {
            await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(_objectIds[userId], roles, TestContext.CancellationToken));
        }
    }

    private Task AddNotificationsAsync(params Notification[] notifications) =>
        AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            var repository = services.GetRequiredService<INotificationRepository>();
            foreach (var notification in notifications)
            {
                repository.Add(notification);
            }

            await services.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });

    private Task<T> InboxAsync<T>(int userId, string[] roles, Func<NotificationInbox, Task<T>> operation) => AsAsync(userId, roles, operation);

    private Task<string> NotificationRowsAsync() =>
        InScopeAsync<PlatformDbContext, string>(async db => string.Join(';', (await db.Set<Notification>().OrderBy(n => n.Id).ToListAsync(TestContext.CancellationToken))
            .Select(n => $"{n.RecipientUserId} {n.Type} {n.ChangeRequestId} {n.SourceKind} {n.SourceId}")));

    // Refuses the next insert into one table, once, as a failed write inside the command's transaction.
    private sealed class FailingInsert : DbCommandInterceptor
    {
        private string? _table;

        public bool Fired { get; private set; }

        public void Arm(string table) => _table = table;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Refuse(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Refuse(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Refuse(DbCommand command)
        {
            if (_table is { } table && command.CommandText.Contains($"INSERT INTO [{table}]", StringComparison.Ordinal))
            {
                _table = null;
                Fired = true;
                throw new InvalidOperationException($"The test refused the insert into {table}.");
            }
        }
    }
}
