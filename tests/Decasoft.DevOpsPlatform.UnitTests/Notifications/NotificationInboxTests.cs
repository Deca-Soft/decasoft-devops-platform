using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Requests;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Notifications;

[TestClass]
public sealed class NotificationInboxTests
{
    private const int Requester = 7;
    private const int Approver = 9;
    private const int SecondApprover = 10;
    private const int SeenProjectId = 3;
    private const int HiddenProjectId = 4;
    private const string BundleHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task AnItemForARequestTheReaderCanNotSeeIsNeitherListedNorCounted()
    {
        var setup = new Setup();
        var seen = setup.Request(SeenProjectId, environmentId: 30, "stseen01");
        var hidden = setup.Request(HiddenProjectId, environmentId: 40, "sthidden01");
        setup.Notify(Requester, NotificationType.Approved, seen);
        setup.Notify(Requester, NotificationType.Approved, hidden);
        var reader = new RequestUser(Requester, AppRoles.Requester);

        var list = await setup.Inbox(reader).ListAsync(CancellationToken.None);
        var badge = await setup.Inbox(reader).GetBadgeAsync(CancellationToken.None);

        Assert.AreEqual(seen.Id, Assert.ContainsSingle(list.Items).ChangeRequestId);
        Assert.AreEqual(1, badge.Unread);
    }

    [TestMethod]
    public async Task AnApprovalItemStopsCountingAndSaysItNoLongerNeedsTheReaderOnceTheRequestIsDecided()
    {
        var setup = new Setup();
        var request = setup.Submitted(SeenProjectId, environmentId: 30, "stseen01");
        setup.Notify(Approver, NotificationType.ApprovalNeeded, request);
        var reader = new RequestUser(Approver, AppRoles.Approver);
        var waiting = await setup.Inbox(reader).GetBadgeAsync(CancellationToken.None);

        request.Approve(request.Version, Guid.NewGuid(), SecondApprover, BundleHash, isProduction: false, At);
        var badge = await setup.Inbox(reader).GetBadgeAsync(CancellationToken.None);
        var list = await setup.Inbox(reader).ListAsync(CancellationToken.None);

        Assert.AreEqual(1, waiting.Unread, "Arranged: while the request waits, the item counts.");
        Assert.AreEqual(0, badge.Unread);
        Assert.AreEqual(NotificationState.NoLongerNeedsYou, Assert.ContainsSingle(list.Items).State);
    }

    [TestMethod]
    public async Task ASecondProductionApprovalItemStillNeedsEveryApproverButTheFirst()
    {
        var setup = new Setup();
        var request = setup.Submitted(SeenProjectId, environmentId: 30, "stseen01");
        setup.Notify(Approver, NotificationType.ApprovalNeeded, request);
        setup.Notify(SecondApprover, NotificationType.ApprovalNeeded, request);

        request.Approve(request.Version, Guid.NewGuid(), Approver, BundleHash, isProduction: true, At);

        Assert.AreEqual(0, (await setup.Inbox(new RequestUser(Approver, AppRoles.Approver)).GetBadgeAsync(CancellationToken.None)).Unread);
        Assert.AreEqual(1, (await setup.Inbox(new RequestUser(SecondApprover, AppRoles.BackupApprover)).GetBadgeAsync(CancellationToken.None)).Unread);
    }

    [TestMethod]
    public async Task AResubmittedRequestCountsOnceAndItsEarlierApprovalItemNoLongerNeedsTheReader()
    {
        var setup = new Setup();
        var request = setup.Submitted(SeenProjectId, environmentId: 30, "stseen01");
        var first = setup.Notify(Approver, NotificationType.ApprovalNeeded, request);
        request.AddVersion(request.Version, Guid.NewGuid(), Requester, BundleHash, [], At);
        request.Submit(request.Version);
        var second = setup.Notify(Approver, NotificationType.ApprovalNeeded, request);
        var reader = new RequestUser(Approver, AppRoles.Approver);

        var badge = await setup.Inbox(reader).GetBadgeAsync(CancellationToken.None);
        var list = await setup.Inbox(reader).ListAsync(CancellationToken.None);

        Assert.AreEqual(1, badge.Unread);
        Assert.AreEqual(
            $"{second} {NotificationState.Unread};{first} {NotificationState.NoLongerNeedsYou}",
            string.Join(';', list.Items.Select(i => $"{i.NotificationId} {i.State}")));
    }

    [TestMethod]
    public async Task ASecondProductionApprovalItemReplacesTheSubmissionsOneInTheCountAndTheList()
    {
        var setup = new Setup();
        var request = setup.Submitted(SeenProjectId, environmentId: 30, "stseen01");
        var submission = setup.Notify(SecondApprover, NotificationType.ApprovalNeeded, request);
        request.Approve(request.Version, Guid.NewGuid(), Approver, BundleHash, isProduction: true, At);
        var firstApproval = setup.Notify(SecondApprover, NotificationType.ApprovalNeeded, request);
        var reader = new RequestUser(SecondApprover, AppRoles.BackupApprover);

        var badge = await setup.Inbox(reader).GetBadgeAsync(CancellationToken.None);
        var list = await setup.Inbox(reader).ListAsync(CancellationToken.None);

        Assert.AreEqual(1, badge.Unread);
        Assert.AreEqual(
            $"{firstApproval} {NotificationState.Unread};{submission} {NotificationState.NoLongerNeedsYou}",
            string.Join(';', list.Items.Select(i => $"{i.NotificationId} {i.State}")));
    }

    [TestMethod]
    public async Task ApprovalItemsAreLeftOutForAReaderWhoseRolesNoLongerDecide()
    {
        var setup = new Setup();
        var request = setup.Submitted(SeenProjectId, environmentId: 30, "stseen01");
        setup.Notify(Requester, NotificationType.ApprovalNeeded, request);
        setup.Notify(Requester, NotificationType.PreviewSucceeded, request);
        var reader = new RequestUser(Requester, AppRoles.Requester);

        var list = await setup.Inbox(reader).ListAsync(CancellationToken.None);
        var badge = await setup.Inbox(reader).GetBadgeAsync(CancellationToken.None);

        Assert.AreEqual(NotificationType.PreviewSucceeded, Assert.ContainsSingle(list.Items).Type);
        Assert.AreEqual(1, badge.Unread);
    }

    [TestMethod]
    public async Task TheListShowsTheFiftyNewestNewestFirstAndSaysThereAreMore()
    {
        var setup = new Setup();
        var request = setup.Request(SeenProjectId, environmentId: 30, "stseen01");
        var ids = Enumerable.Range(1, Notification.ListMaxCount + 1).Select(_ => setup.Notify(Requester, NotificationType.PreviewSucceeded, request)).ToList();

        var list = await setup.Inbox(new RequestUser(Requester, AppRoles.Requester)).ListAsync(CancellationToken.None);

        Assert.HasCount(Notification.ListMaxCount, list.Items);
        Assert.IsTrue(list.MoreThanListed);
        CollectionAssert.AreEqual(ids.Skip(1).Reverse().ToList(), list.Items.Select(i => i.NotificationId).ToList());
    }

    [TestMethod]
    [DataRow(Notification.BadgeMaxCount, Notification.BadgeMaxCount, false)]
    [DataRow(Notification.BadgeMaxCount + 1, Notification.BadgeMaxCount, true)]
    [DataRow(Notification.BadgeMaxCount + 30, Notification.BadgeMaxCount, true)]
    public async Task TheBadgeCountsUpToNinetyNineAndThenSaysThereAreMore(int unread, int shown, bool more)
    {
        var setup = new Setup();
        var request = setup.Request(SeenProjectId, environmentId: 30, "stseen01");
        for (var i = 0; i < unread; i++)
        {
            setup.Notify(Requester, NotificationType.PreviewSucceeded, request);
        }

        var badge = await setup.Inbox(new RequestUser(Requester, AppRoles.Requester)).GetBadgeAsync(CancellationToken.None);

        Assert.AreEqual($"{shown}|{more}|{Requester}", $"{badge.Unread}|{badge.MoreThanCounted}|{badge.UserId}");
    }

    [TestMethod]
    public async Task MarkAllReadStopsAtTheNewestItemTheReaderWasShownAndTellsTheReadersOtherTabs()
    {
        var setup = new Setup();
        var request = setup.Request(SeenProjectId, environmentId: 30, "stseen01");
        setup.Notify(Requester, NotificationType.PreviewFailed, request);
        var newestShown = setup.Notify(Requester, NotificationType.PreviewSucceeded, request);
        setup.Notify(Requester, NotificationType.Approved, request);
        var reader = new RequestUser(Requester, AppRoles.Requester);

        await setup.Inbox(reader).MarkAllReadAsync(newestShown, CancellationToken.None);

        Assert.AreEqual("True,True,False", string.Join(',', setup.Store.Notifications.Select(n => n.ReadAtUtc is not null)));
        CollectionAssert.AreEqual(new[] { Requester }, Assert.ContainsSingle(setup.Heard).ToArray());
    }

    [TestMethod]
    public async Task MarkingReadKeepsTheFirstReadTimeAndAnotherPersonsItemIsLeftAsItIs()
    {
        var setup = new Setup();
        var request = setup.Request(SeenProjectId, environmentId: 30, "stseen01");
        var mine = setup.Notify(Requester, NotificationType.Approved, request);
        var theirs = setup.Notify(Approver, NotificationType.ApprovalNeeded, request);
        var reader = new RequestUser(Requester, AppRoles.Requester);

        await setup.Inbox(reader).MarkReadAsync(mine, CancellationToken.None);
        setup.Time.Advance(TimeSpan.FromHours(1));
        await setup.Inbox(reader).MarkReadAsync(mine, CancellationToken.None);
        await setup.Inbox(reader).MarkReadAsync(theirs, CancellationToken.None);

        Assert.AreEqual(At, setup.Store.Notifications.Single(n => n.Id == mine).ReadAtUtc);
        Assert.IsNull(setup.Store.Notifications.Single(n => n.Id == theirs).ReadAtUtc);
        Assert.ContainsSingle(setup.Heard, "Only the first mark changed anything to tell.");
    }

    [TestMethod]
    public async Task ARejectionShowsTheReasonItsDecisionsAuditEntryKeeps()
    {
        var setup = new Setup();
        var request = setup.Submitted(SeenProjectId, environmentId: 30, "stseen01");
        var decision = request.Reject(request.Version, Guid.NewGuid(), Approver, BundleHash, isProduction: false, At);
        var entry = AuditEntry.RequestRejected(Guid.NewGuid(), decision, """{"reason":"Use Standard_ZRS."}""", At);
        typeof(AuditEntry).GetProperty(nameof(AuditEntry.Id))!.SetValue(entry, 900);
        setup.Store.Audit.Add(entry);
        setup.Notify(Requester, NotificationType.Rejected, request, sourceId: 900);

        var item = Assert.ContainsSingle((await setup.Inbox(new RequestUser(Requester, AppRoles.Requester)).ListAsync(CancellationToken.None)).Items);

        Assert.AreEqual($"{NotificationType.Rejected}|Use Standard_ZRS.|{BlueprintRegistry.StoragePrivate.Title} stseen01", $"{item.Type}|{item.Reason}|{item.RequestTitle}");
    }

    private sealed class Setup
    {
        private int _nextSourceId = 1;

        public Setup()
        {
            foreach (var (projectId, key) in new[] { (SeenProjectId, "seen"), (HiddenProjectId, "hidden") })
            {
                var project = Project.Create(Guid.NewGuid(), key, key);
                FakeRequestStore.SetId(project, projectId);
                Store.Projects.Add(project);
            }

            Store.Members.Add((SeenProjectId, RequestUser.ObjectIdOf(Requester)));
            Events.Events.SubscribeToNotifications(Heard.Add);
        }

        public FakeRequestStore Store { get; } = new();

        public FakeTimeProvider Time { get; } = new(At);

        public RequestEventNotifier Events { get; } = new(NullLogger<RequestEventNotifier>.Instance);

        public List<IReadOnlyList<int>> Heard { get; } = [];

        public NotificationInbox Inbox(RequestUser reader) =>
            new(Store, new NotificationItems(Store, Store), new RoleAuthorizer(reader), new VisibleScopeResolver(reader), reader, Events, Time);

        public ChangeRequest Request(int projectId, int environmentId, string instanceName)
        {
            var request = ChangeRequest.Create(Guid.NewGuid(), Store.Projects.Single(p => p.Id == projectId), environmentId, BlueprintRegistry.StoragePrivate.Key, instanceName, Requester);
            FakeRequestStore.SetId(request, 100 + Store.Requests.Count);
            Store.Requests.Add(request);
            return request;
        }

        public ChangeRequest Submitted(int projectId, int environmentId, string instanceName)
        {
            var request = Request(projectId, environmentId, instanceName);
            request.AddVersion(request.Version, Guid.NewGuid(), Requester, BundleHash, [], At);
            request.Submit(request.Version);
            return request;
        }

        public int Notify(int recipientUserId, NotificationType type, ChangeRequest request, int? sourceId = null)
        {
            var notification = Notification.Create(recipientUserId, type, request.Id, NotificationSource.AuditEntry, sourceId ?? _nextSourceId++, At);
            typeof(Notification).GetProperty(nameof(Notification.Id))!.SetValue(notification, Store.Notifications.Count + 1);
            Store.Notifications.Add(notification);
            return notification.Id;
        }
    }
}
