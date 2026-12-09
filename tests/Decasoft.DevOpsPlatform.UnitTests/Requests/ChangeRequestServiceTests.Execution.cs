using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// The Execution page's lists and the run history (DOP-193): one read per status the page groups, within the reader's request scope.
public sealed partial class ChangeRequestServiceTests
{
    [TestMethod]
    public async Task TheExecutionListsHoldOnlyApprovedFailedRunAndVerifiedRequestsEachUnderItsOwnStatus()
    {
        var setup = new Setup();
        var made = await OneInEachStatusAsync(setup);

        var listed = await setup.Runs(new RequestUser(Outsider, AppRoles.Admin)).ListExecutionAsync(CancellationToken.None);

        Assert.AreEqual(
            $"Approved:{made[ChangeRequestStatus.Approved]};Failed:{made[ChangeRequestStatus.Failed]};Run:{made[ChangeRequestStatus.Run]};Verified:{made[ChangeRequestStatus.Verified]}",
            string.Join(';', listed.Groups.Select(g => $"{g.Status}:{string.Join(',', g.Requests.Select(r => r.Request.ChangeRequestId))}")));
        Assert.IsTrue(listed.Groups.All(g => g.Requests.All(r => r.Request.Status == g.Status) && !g.MoreThanListed));
    }

    [TestMethod]
    public async Task TheExecutionListsHoldOnlyTheRequestsTheReadersRequestScopeSees()
    {
        var setup = new Setup();
        var approved = await setup.SubmittedAsync();
        await setup.ApproveAsync(approved, new RequestUser(Approver, AppRoles.Approver));

        string Listed(ExecutionListDto list) => string.Join(',', list.Groups.SelectMany(g => g.Requests).Select(r => r.Request.ChangeRequestId));
        var member = await setup.Runs(new RequestUser(OtherMember, AppRoles.Requester)).ListExecutionAsync(CancellationToken.None);
        var outsider = await setup.Runs(new RequestUser(Outsider, AppRoles.Requester)).ListExecutionAsync(CancellationToken.None);
        var viewer = await setup.Runs(new RequestUser(OtherMember, AppRoles.Viewer)).ListExecutionAsync(CancellationToken.None);
        var approver = await setup.Runs(new RequestUser(Outsider, AppRoles.BackupApprover)).ListExecutionAsync(CancellationToken.None);

        Assert.AreEqual($"{approved}", Listed(member), "A member sees another member's request: the lists aren't limited to the reader's own.");
        Assert.AreEqual(string.Empty, Listed(outsider));
        Assert.AreEqual(string.Empty, Listed(viewer), "A Viewer's request scope sees no request (VisibilityTable.RequestRows).");
        Assert.AreEqual($"{approved}", Listed(approver));
        Assert.HasCount(4, viewer.Groups, "Every group is answered, empty or not.");
    }

    [TestMethod]
    public async Task TheRequestPageListsEveryAttemptOfEveryVersionWithItsNewestCheckAndWhoMarkedIt()
    {
        var setup = new Setup();
        var requester = new RequestUser(Requester, AppRoles.Requester);
        var approver = new RequestUser(Approver, AppRoles.Approver);
        var requestId = await setup.ApprovedAsync();
        await MarkRunAsync(setup, requestId, requester);
        setup.Reader.Changes = [];
        await setup.PassAsync();
        Assert.AreEqual(VerificationStatus.CouldNotVerify, setup.Store.Verifications[^1].Status, "Arranged: the first check of attempt 1 concluded nothing.");
        await VerifyAgainAsync(setup, requestId, requester);
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.Create, [])];
        await setup.PassAsync();
        await setup.Runs(approver).RetryAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);
        await MarkRunAsync(setup, requestId, approver);
        await setup.PassAsync();
        await FixAsync(setup, requestId, requester);
        SucceededPreviewOf(setup, requestId, Setup.Inputs(requestId, sku: "Standard_ZRS"));
        await setup.Drafts(requester).SubmitAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);
        await setup.ApproveAsync(requestId, approver);
        await MarkRunAsync(setup, requestId, requester);
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.NoChange, [])];
        await setup.PassAsync();

        var asRequester = (await setup.Views(requester).GetPageAsync(requestId, CancellationToken.None)).RunHistory!;
        var asApprover = (await setup.Views(approver).GetPageAsync(requestId, CancellationToken.None)).RunHistory!;

        Assert.AreEqual(
            $"2|1|{At}|{RequestActor.You}|{VerificationStatus.Verified};1|2|{At}|{RequestActor.Other}|{VerificationStatus.Differences};1|1|{At}|{RequestActor.You}|{VerificationStatus.Differences}",
            string.Join(';', asRequester.Runs.Select(r => $"{r.VersionNumber}|{r.Attempt}|{r.MarkedAtUtc}|{r.MarkedBy}|{r.Verification}")));
        Assert.AreEqual($"{RequestActor.Requester},{RequestActor.You},{RequestActor.Requester}", string.Join(',', asApprover.Runs.Select(r => r.MarkedBy)));
        Assert.IsFalse(asRequester.MoreThanListed);
    }

    [TestMethod]
    public async Task AnAttemptARetryAddedIsListedAsNotRunWithNoCheck()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        await MarkRunAsync(setup, requestId, new RequestUser(Requester, AppRoles.Requester));
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.Create, [])];
        await setup.PassAsync();
        await setup.Runs(new RequestUser(Requester, AppRoles.Requester)).RetryAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);

        var history = (await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None)).RunHistory!;

        Assert.AreEqual(
            $"1|2|||;1|1|{At}|{RequestActor.You}|{VerificationStatus.Differences}",
            string.Join(';', history.Runs.Select(r => $"{r.VersionNumber}|{r.Attempt}|{r.MarkedAtUtc}|{r.MarkedBy}|{r.Verification}")));
    }

    [TestMethod]
    [DataRow("approved", true)]
    [DataRow("superseded", false)]
    [DataRow("cancelled", false)]
    public async Task AnAttemptNotMarkedAsRunWaitsOnlyWhileItsVersionIsTheApprovedCurrentOne(string then, bool waits)
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();
        var requester = new RequestUser(Requester, AppRoles.Requester);
        await MarkRunAsync(setup, requestId, requester);
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.Create, [])];
        await setup.PassAsync();
        await setup.Runs(requester).RetryAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);
        if (then == "superseded")
        {
            await FixAsync(setup, requestId, requester);
        }
        else if (then == "cancelled")
        {
            await setup.Drafts(requester).CancelAsync(new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), CancellationToken.None);
        }

        var history = (await setup.Views(requester).GetPageAsync(requestId, CancellationToken.None)).RunHistory!;

        Assert.AreEqual($"1|2|{waits};1|1|False", string.Join(';', history.Runs.Select(r => $"{r.VersionNumber}|{r.Attempt}|{r.Waiting}")));
    }

    [TestMethod]
    public async Task ARequestNeverRunHasNoRunHistory()
    {
        var setup = new Setup();
        var requestId = await setup.ApprovedAsync();

        var page = await setup.Views(new RequestUser(Requester, AppRoles.Requester)).GetPageAsync(requestId, CancellationToken.None);

        Assert.IsNull(page.RunHistory);
    }

    // One request in each status, on stacks of their own wherever the status holds its stack.
    private static async Task<Dictionary<ChangeRequestStatus, int>> OneInEachStatusAsync(Setup setup)
    {
        var requester = new RequestUser(Requester, AppRoles.Requester);
        var approver = new RequestUser(Approver, AppRoles.Approver);
        var made = new Dictionary<ChangeRequestStatus, int>();

        made[ChangeRequestStatus.Verified] = await setup.ApprovedAsync();
        await MarkRunAsync(setup, made[ChangeRequestStatus.Verified], requester);
        await setup.PassAsync();

        made[ChangeRequestStatus.Failed] = await setup.ApprovedAsync();
        await MarkRunAsync(setup, made[ChangeRequestStatus.Failed], requester);
        setup.Reader.Changes = [new(Storage, PreviewChangeKind.Create, [])];
        await setup.PassAsync();

        made[ChangeRequestStatus.Run] = await setup.ApprovedAsync();
        await MarkRunAsync(setup, made[ChangeRequestStatus.Run], requester);
        made[ChangeRequestStatus.Approved] = await setup.ApprovedAsync();

        made[ChangeRequestStatus.Draft] = await setup.DraftWithVersionAsync(instanceName: "stdraft01");
        made[ChangeRequestStatus.Submitted] = await setup.SubmittedAsync(instanceName: "stsubmitted01");
        made[ChangeRequestStatus.Rejected] = await setup.SubmittedAsync(instanceName: "strejected01");
        var rejected = setup.Request(made[ChangeRequestStatus.Rejected]);
        await setup.Approvals(approver).RejectAsync(new(Guid.NewGuid(), rejected.Id, rejected.Version, rejected.LatestBundleHash!, "Use Standard_ZRS."), CancellationToken.None);
        made[ChangeRequestStatus.Cancelled] = await setup.SubmittedAsync(instanceName: "stcancelled01");
        await setup.Drafts(requester).CancelAsync(new(Guid.NewGuid(), made[ChangeRequestStatus.Cancelled], setup.Request(made[ChangeRequestStatus.Cancelled]).Version), CancellationToken.None);

        Assert.AreEqual(
            string.Join(',', Enum.GetValues<ChangeRequestStatus>()),
            string.Join(',', made.OrderBy(m => m.Key).Select(m => setup.Request(m.Value).Status)),
            "Arranged: one request in each status.");
        return made;
    }
}
