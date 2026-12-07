using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// Who each committed request command notifies, in its own transaction.
public sealed partial class ChangeRequestServiceTests
{
    private const int Admin = 12;

    [TestMethod]
    public async Task ASubmissionNotifiesEveryoneWhoseLastSignInCouldDecideButTheRequesterAndTellsTheirBellsOnceCommitted()
    {
        var setup = new Setup();
        SignedIn(setup);
        var heard = new List<IReadOnlyList<int>>();
        setup.Events.Events.SubscribeToNotifications(heard.Add);

        var requestId = await setup.SubmittedAsync();

        var submitted = setup.Store.Audit.Single(a => a.Action == AuditEntry.ChangeRequestSubmitted);
        Assert.AreEqual($"{Approver},{SecondApprover},{Admin}", Recipients(setup, NotificationType.ApprovalNeeded));
        Assert.IsTrue(setup.Store.Notifications.All(n => n.ChangeRequestId == requestId && n.SourceKind == NotificationSource.AuditEntry && n.SourceId == submitted.Id));
        CollectionAssert.AreEqual(new[] { Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task AFirstProductionApprovalTellsTheRequesterASecondIsNeededAndAsksEveryOtherDecidingPersonButTheFirstApprover()
    {
        var setup = new Setup(isProduction: true);
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var afterSubmit = setup.Store.Notifications.Count;

        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));

        var approval = setup.Store.Audit.Single(a => a.Action == AuditEntry.ChangeRequestApproved);
        var added = setup.Store.Notifications.Skip(afterSubmit).ToList();
        Assert.AreEqual(
            $"{Requester} {NotificationType.SecondApprovalNeeded};{SecondApprover} {NotificationType.ApprovalNeeded};{Admin} {NotificationType.ApprovalNeeded}",
            string.Join(';', added.Select(n => $"{n.RecipientUserId} {n.Type}")));
        Assert.IsTrue(added.All(n => n.SourceId == approval.Id));
    }

    [TestMethod]
    public async Task AnApprovalARejectionAndAnAdminsCancelEachNotifyTheRequesterOnly()
    {
        var setup = new Setup();
        SignedIn(setup);
        var approved = await setup.SubmittedAsync();
        var rejected = await setup.SubmittedAsync(instanceName: "stbilling02");
        var cancelled = await setup.DraftWithVersionAsync(instanceName: "stbilling03");
        var afterSetup = setup.Store.Notifications.Count;

        await setup.ApproveAsync(approved, new RequestUser(Approver, AppRoles.Approver));
        await setup.Approvals(new RequestUser(Approver, AppRoles.Approver))
            .RejectAsync(new(Guid.NewGuid(), rejected, setup.Request(rejected).Version, setup.Request(rejected).LatestBundleHash!, "Use Standard_ZRS."), CancellationToken.None);
        await setup.Drafts(new RequestUser(Admin, AppRoles.Admin)).CancelAsync(new(Guid.NewGuid(), cancelled, setup.Request(cancelled).Version), CancellationToken.None);

        Assert.AreEqual(
            $"{Requester} {NotificationType.Approved} {approved};{Requester} {NotificationType.Rejected} {rejected};{Requester} {NotificationType.CancelledByAdmin} {cancelled}",
            string.Join(';', setup.Store.Notifications.Skip(afterSetup).Select(n => $"{n.RecipientUserId} {n.Type} {n.ChangeRequestId}")));
    }

    [TestMethod]
    public async Task ARequesterWhoCancelsTheirOwnRequestNotifiesNobody()
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.DraftWithVersionAsync();

        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).CancelAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);

        Assert.IsEmpty(setup.Store.Notifications);
    }

    [TestMethod]
    public async Task ADecisionRepeatedWithItsKeyNotifiesOnceAndTellsTheBellOnce()
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var heard = new List<IReadOnlyList<int>>();
        setup.Events.Events.SubscribeToNotifications(heard.Add);
        var command = new Application.Requests.DecideRequestCommand(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!);

        await setup.Approvals(new RequestUser(Approver, AppRoles.Approver)).ApproveAsync(command, CancellationToken.None);
        await setup.Approvals(new RequestUser(Approver, AppRoles.Approver)).ApproveAsync(command, CancellationToken.None);

        Assert.AreEqual($"{Requester}", Recipients(setup, NotificationType.Approved));
        Assert.ContainsSingle(heard);
    }

    [TestMethod]
    public async Task ASubmissionRunAgainAfterItsCommitAnswerWasLostPublishesTheRequestAndItsApproversOnce()
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.DraftWithVersionAsync();
        setup.SucceededPreview(requestId);
        var changes = new List<RequestEvent>();
        var heard = new List<IReadOnlyList<int>>();
        setup.Events.Events.Subscribe(changes.Add);
        setup.Events.Events.SubscribeToNotifications(heard.Add);
        setup.Store.LoseNextCommitAnswer = true;

        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).SubmitAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);

        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, setup.Request(requestId).Version), Assert.ContainsSingle(changes));
        CollectionAssert.AreEqual(new[] { Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task ADecisionRunAgainAfterItsCommitAnswerWasLostPublishesTheRequestAndItsRequesterOnce()
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var changes = new List<RequestEvent>();
        var heard = new List<IReadOnlyList<int>>();
        setup.Events.Events.Subscribe(changes.Add);
        setup.Events.Events.SubscribeToNotifications(heard.Add);
        setup.Store.LoseNextCommitAnswer = true;

        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));

        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, setup.Request(requestId).Version), Assert.ContainsSingle(changes));
        CollectionAssert.AreEqual(new[] { Requester }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task ASubmissionWhoseCommitFailsLeavesNoNotificationAndTellsNoBell()
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.DraftWithVersionAsync();
        setup.SucceededPreview(requestId);
        var heard = new List<IReadOnlyList<int>>();
        setup.Events.Events.SubscribeToNotifications(heard.Add);
        setup.Store.DuplicateOnNextCommit = true;

        await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).SubmitAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None));

        Assert.IsEmpty(setup.Store.Notifications);
        Assert.IsEmpty(heard);
    }

    // Who signed in last with which roles; the requester also holds Approver, and nobody else decides.
    private static void SignedIn(Setup setup)
    {
        setup.Users.Roles[Requester] = UserRoles.Requester | UserRoles.Approver;
        setup.Users.Roles[OtherMember] = UserRoles.Requester | UserRoles.Viewer;
        setup.Users.Roles[Approver] = UserRoles.Approver;
        setup.Users.Roles[SecondApprover] = UserRoles.BackupApprover;
        setup.Users.Roles[Admin] = UserRoles.Admin;
    }

    private static string Recipients(Setup setup, NotificationType type) =>
        string.Join(',', setup.Store.Notifications.Where(n => n.Type == type).Select(n => n.RecipientUserId));
}
