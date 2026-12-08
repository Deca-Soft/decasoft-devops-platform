using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.Extensions.Logging;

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

        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, setup.Request(requestId).Version, Requester), Assert.ContainsSingle(changes));
        CollectionAssert.AreEqual(new[] { Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task ADecisionRunAgainAfterItsCommitAnswerWasLostPublishesTheRequestAndEveryoneItTellsOnce()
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

        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, setup.Request(requestId).Version, Requester), Assert.ContainsSingle(changes));
        CollectionAssert.AreEquivalent(new[] { Requester, Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ADecisionTellsTheBellsOfEveryoneTheRequestAskedToDecideAndOfTheDecider(bool approve)
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var heard = new List<IReadOnlyList<int>>();
        setup.Events.Events.SubscribeToNotifications(heard.Add);
        var approvals = setup.Approvals(new RequestUser(Approver, AppRoles.Approver));
        var command = new DecideRequestCommand(Guid.NewGuid(), requestId, setup.Request(requestId).Version, setup.Request(requestId).LatestBundleHash!, "Use Standard_ZRS.");

        await (approve ? approvals.ApproveAsync(command, CancellationToken.None) : approvals.RejectAsync(command, CancellationToken.None));

        CollectionAssert.AreEquivalent(new[] { Requester, Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task AFirstProductionApprovalAlsoTellsTheFirstApproverWhoseOwnItemStoppedCounting()
    {
        var setup = new Setup(isProduction: true);
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var heard = new List<IReadOnlyList<int>>();
        setup.Events.Events.SubscribeToNotifications(heard.Add);

        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));

        CollectionAssert.AreEquivalent(new[] { Requester, Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    [DataRow(Requester, AppRoles.Requester)]
    [DataRow(Admin, AppRoles.Admin)]
    public async Task CancellingASubmittedRequestTellsTheBellsOfEveryoneItAskedToDecideAndOfTheOneWhoCancelled(int cancelledBy, string role)
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var heard = new List<IReadOnlyList<int>>();
        setup.Events.Events.SubscribeToNotifications(heard.Add);

        await setup.Drafts(new RequestUser(cancelledBy, role)).CancelAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);

        CollectionAssert.AreEquivalent(new[] { Requester, Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task ANewVersionOfASubmittedRequestTellsTheBellsOfEveryoneItAskedToDecide()
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var heard = new List<IReadOnlyList<int>>();
        setup.Events.Events.SubscribeToNotifications(heard.Add);

        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .AddVersionAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), Setup.Inputs(requestId), StackSettings.Default, CancellationToken.None);

        Assert.AreEqual(ChangeRequestStatus.Draft, setup.Request(requestId).Status, "Arranged: the new version ended the wait.");
        CollectionAssert.AreEquivalent(new[] { Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task ACancelRunAgainAfterItsCommitAnswerWasLostTellsEveryoneItAskedToDecideOnce()
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var heard = new List<IReadOnlyList<int>>();
        setup.Events.Events.SubscribeToNotifications(heard.Add);
        setup.Store.LoseNextCommitAnswer = true;

        await setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).CancelAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);

        CollectionAssert.AreEquivalent(new[] { Requester, Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task MoreDecidingPeopleThanTheCapAreToldUpToItAndTheCutIsLoggedWithoutIds()
    {
        var setup = new Setup();
        foreach (var userId in Enumerable.Range(1000, Notification.MaxApproversNotified + 1))
        {
            setup.Users.Roles[userId] = UserRoles.Approver;
        }

        await setup.SubmittedAsync();

        Assert.HasCount(Notification.MaxApproversNotified, setup.Store.Notifications);
        Assert.AreEqual(1000 + Notification.MaxApproversNotified - 1, setup.Store.Notifications.Max(n => n.RecipientUserId), "The lowest ids are told.");
        var cut = Assert.ContainsSingle(setup.NotificationLog.Entries);
        Assert.AreEqual(LogLevel.Warning, cut.Level);
        Assert.IsFalse(cut.State.Any(value => value.Value is int id && id >= 1000), "No user id is logged.");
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

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ADecisionSucceedsAndTellsEveryoneEvenWhenWhomToTellCanNoLongerBeReadAfterItsCommit(bool cancelled)
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var (changes, heard) = Listen(setup);
        setup.Store.RecipientsReadFailsOutsideTransactions = Failure(cancelled);

        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));

        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, setup.Request(requestId).Version, Requester), Assert.ContainsSingle(changes));
        CollectionAssert.AreEquivalent(new[] { Requester, Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnAdminsCancelSucceedsAndTellsEveryoneEvenWhenWhomToTellCanNoLongerBeReadAfterItsCommit(bool cancelled)
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var (changes, heard) = Listen(setup);
        setup.Store.RecipientsReadFailsOutsideTransactions = Failure(cancelled);

        await setup.Drafts(new RequestUser(Admin, AppRoles.Admin)).CancelAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);

        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, setup.Request(requestId).Version, Requester), Assert.ContainsSingle(changes));
        CollectionAssert.AreEquivalent(new[] { Requester, Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ANewVersionSucceedsAndTellsEveryoneItAskedToDecideEvenWhenTheyCanNoLongerBeReadAfterItsCommit(bool cancelled)
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var (changes, heard) = Listen(setup);
        setup.Store.RecipientsReadFailsOutsideTransactions = Failure(cancelled);

        var number = await setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .AddVersionAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), Setup.Inputs(requestId), StackSettings.Default, CancellationToken.None);

        Assert.AreEqual(2, number);
        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, setup.Request(requestId).Version, Requester), Assert.ContainsSingle(changes));
        CollectionAssert.AreEquivalent(new[] { Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    public async Task ADecisionRunAgainAfterItsCommitAnswerWasLostTellsEveryoneEvenWhenTheyCanNoLongerBeReadAfterThatCommit()
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var (changes, heard) = Listen(setup);
        setup.Store.LoseNextCommitAnswer = true;
        setup.Store.RecipientsReadFailsOutsideTransactions = Failure(cancelled: false);

        await setup.ApproveAsync(requestId, new RequestUser(Approver, AppRoles.Approver));

        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, setup.Request(requestId).Version, Requester), Assert.ContainsSingle(changes));
        CollectionAssert.AreEquivalent(new[] { Requester, Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ANewVersionRunAgainAfterItsCommitAnswerWasLostPublishesTheRequestAndTellsEveryoneItAskedToDecideOnce(bool recipientsReadFailsAfterCommit)
    {
        var setup = new Setup();
        SignedIn(setup);
        var requestId = await setup.SubmittedAsync();
        var (changes, heard) = Listen(setup);
        setup.Store.LoseNextCommitAnswer = true;
        setup.Store.RecipientsReadFailsOutsideTransactions = recipientsReadFailsAfterCommit ? Failure(cancelled: false) : null;

        var number = await setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .AddVersionAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), Setup.Inputs(requestId), StackSettings.Default, CancellationToken.None);

        Assert.AreEqual(2, number);
        Assert.HasCount(2, setup.Request(requestId).Versions);
        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, requestId, setup.Request(requestId).Version, Requester), Assert.ContainsSingle(changes));
        CollectionAssert.AreEquivalent(new[] { Approver, SecondApprover, Admin }, Assert.ContainsSingle(heard).ToArray());
    }

    private static (List<RequestEvent> Changes, List<IReadOnlyList<int>> Heard) Listen(Setup setup)
    {
        var changes = new List<RequestEvent>();
        var heard = new List<IReadOnlyList<int>>();
        setup.Events.Events.Subscribe(changes.Add);
        setup.Events.Events.SubscribeToNotifications(heard.Add);
        return (changes, heard);
    }

    private static Exception Failure(bool cancelled) => cancelled ? new OperationCanceledException() : new TimeoutException("The server went away.");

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
