using Bunit;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// The request page's run panel (DOP-190): Mark as run, offered as the service allows it, behind its confirmation.
public sealed partial class RequestPagesTests
{
    private const string MarkRun = $"[data-testid={TestIds.RequestMarkRun}]";
    private const string ReadyItems = $"[data-testid={TestIds.ApprovalsRunList}] [data-testid={TestIds.RequestListItem}]";

    // The inbox reads the list of requests ready to run too; a test that doesn't care gets an empty one.
    // Nor does Run show (DOP-170) unless the test says the reader may press it.
    [TestInitialize]
    public void NothingIsReadyToRunUnlessTheTestSaysSo()
    {
        Runner.Answer<ChangeRequestRuns, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [], MoreThanListed: false));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(ExecutionOn: false, MayRun: false));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MarkAsRunIsOfferedToTheRequesterAndToAnApproverWhileTheRequestIsApproved(bool isMine)
    {
        Decides(!isMine);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: isMine, status: ChangeRequestStatus.Approved, mayMarkRun: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("Mark as run", page.Find(MarkRun).TextContent.Trim());
        Assert.Contains("can't confirm", page.Find($"[data-testid={TestIds.RequestRun}]").TextContent);
    }

    [TestMethod]
    public void MarkAsRunIsNotOfferedToAPersonTheServiceWouldRefuse()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved, showsDeployment: false, mayMarkRun: false));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll(MarkRun));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestRun}]"));
    }

    [TestMethod]
    [DataRow(ChangeRequestStatus.Draft)]
    [DataRow(ChangeRequestStatus.Submitted)]
    [DataRow(ChangeRequestStatus.Rejected)]
    [DataRow(ChangeRequestStatus.Cancelled)]
    [DataRow(ChangeRequestStatus.Run)]
    [DataRow(ChangeRequestStatus.Verified)]
    [DataRow(ChangeRequestStatus.Failed)]
    public void MarkAsRunIsOfferedOnlyWhileTheRequestIsApproved(ChangeRequestStatus status)
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: status, mayMarkRun: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll(MarkRun));
    }

    [TestMethod]
    public void MarkAsRunConfirmedSendsTheShownVersionWithANewKeyAndReadsTheRequestAgain()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Approved, mayMarkRun: true));
        Runner.Complete<ChangeRequestRuns>();
        using var context = CreateContext();
        var page = RenderDetail(context);
        var reads = Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>().Count;

        page.Find(MarkRun).Click();
        Assert.Contains("can't confirm that the approved scripts are what ran", page.WaitForElement(Dialogs).TextContent);
        Assert.IsEmpty(Runner.CommandsRunOn<ChangeRequestRuns>(), "Nothing is sent before the confirmation.");
        FooterButton(page, "Mark as run").Click();
        WaitForTheDispatcher(page);

        var command = Assert.ContainsSingle(Runner.CommandsRunOn<ChangeRequestRuns>()).Captured.OfType<ChangeRequestStepCommand>().Single();
        Assert.AreEqual($"{RequestId}|{RequestVersion}", $"{command.ChangeRequestId}|{command.ExpectedVersion}");
        Assert.AreNotEqual(Guid.Empty, command.CommandKey);
        Assert.HasCount(reads + 1, Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>());
        page.WaitForAssertion(() => Assert.IsEmpty(page.FindAll(Dialogs)));
    }

    [TestMethod]
    public void AMarkAsRunTheServiceRefusesSaysWhyInTheDialog()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Approved, mayMarkRun: true, production: true));
        Runner.FailCommand<ChangeRequestRuns>(new DomainException(ChangeRequestErrorCodes.ApprovalsMissing, DomainErrorKind.Rule, "Fewer approvals than production needs."));
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find(MarkRun).Click();
        FooterButton(page, "Mark as run").Click();
        WaitForTheDispatcher(page);

        Assert.AreEqual(DomainErrorTranslator.Describe(ChangeRequestErrorCodes.ApprovalsMissing), page.Find($"{Dialogs} [role=alert]").TextContent.Trim());
        Assert.AreEqual("Approved", page.Find($"[data-testid={TestIds.RequestStatus}]").TextContent.Trim());
    }

    [TestMethod]
    public void AChangeHeardUnderTheMarkAsRunDialogOffersTheReloadInsteadOfReadingUnderIt()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved, mayMarkRun: true));
        using var context = CreateContext();
        var page = RenderDetail(context);
        page.Find(MarkRun).Click();
        page.WaitForElement(Dialogs);
        var reads = Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>().Count;
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Run, mayMarkRun: true));

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion + 1, Requester);
        WaitForTheDispatcher(page);

        Assert.HasCount(reads, Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>(), "Nothing is read under the open dialog.");
        Assert.StartsWith(DomainErrorTranslator.ChangedElsewhere, page.Find($"[data-testid={TestIds.RequestStale}]").TextContent.Trim());
        Assert.AreEqual("Approved", page.Find($"[data-testid={TestIds.RequestStatus}]").TextContent.Trim(), "The page still shows what the dialog confirms.");
    }

    // The run section may be gone by the time the answer comes: the refusal is the page's, not the section's.
    [TestMethod]
    public void AMarkAsRunRefusedAsStaleClosesTheDialogForThePagesReloadBar()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Approved, mayMarkRun: true));
        Runner.FailCommand<ChangeRequestRuns>(new DomainException(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The request changed."));
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find(MarkRun).Click();
        FooterButton(page, "Mark as run").Click();
        WaitForTheDispatcher(page);

        page.WaitForAssertion(() => Assert.IsEmpty(page.FindAll(Dialogs)));
        Assert.StartsWith(DomainErrorTranslator.ChangedElsewhere, page.Find($"[data-testid={TestIds.RequestStale}]").TextContent.Trim());
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestReload}]"));
    }

    [TestMethod]
    public void TheApprovalsPageListsTheApprovedRequestsReadyToRunBesideThePendingOnes()
    {
        Decides(true);
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(Listing());
        Runner.Answer<ChangeRequestRuns, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [Ready(RequestId + 1)], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        using var context = CreateContext();

        var page = context.Render<Approvals>();

        var item = Assert.ContainsSingle(page.FindAll(ReadyItems));
        Assert.AreEqual($"/approvals?request={RequestId + 1}", item.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Approved", item.TextContent);
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.ApprovalsList}] [data-testid={TestIds.RequestListItem}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.ApprovalsRunEmpty}], [data-testid={TestIds.ApprovalsRunCapped}]"));
    }

    [TestMethod]
    public void WithNothingReadyToRunTheApprovalsPageSaysSo()
    {
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [], MoreThanListed: false));
        Runner.Answer<ChangeRequestRuns, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();

        var page = context.Render<Approvals>();

        Assert.AreEqual("No approved request waits to be marked as run.", page.Find($"[data-testid={TestIds.ApprovalsRunEmpty}]").TextContent.Trim());
        Assert.IsEmpty(page.FindAll(ReadyItems));
    }

    [TestMethod]
    public void AReadyToRunListCutShortSaysOnlyTheOldestAreShown()
    {
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [], MoreThanListed: false));
        Runner.Answer<ChangeRequestRuns, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [Ready(RequestId + 1)], MoreThanListed: true));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();

        var page = context.Render<Approvals>();

        Assert.AreEqual(
            $"Showing the {ChangeRequest.ListMaxCount} oldest approved requests.", page.Find($"[data-testid={TestIds.ApprovalsRunCapped}]").TextContent.Trim());
    }

    [TestMethod]
    public void ARequestMarkedAsRunElsewhereLeavesTheReadyToRunListByPush()
    {
        Runner.Answer<ChangeRequestApprovals, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [], MoreThanListed: false));
        Runner.Answer<ChangeRequestRuns, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [Ready(RequestId + 1)], MoreThanListed: false));
        Runner.Answer<ChangeRequestViews, RequestListNamesDto>(Names());
        using var context = CreateContext();
        var page = context.Render<Approvals>();
        Assert.HasCount(1, page.FindAll(ReadyItems), "Arranged: one request ready to run.");
        Runner.Answer<ChangeRequestRuns, ChangeRequestListDto>(new ChangeRequestListDto(Approver, [], MoreThanListed: false));

        RequestEvents.PublishRequestChanged(RequestId + 1, RequestVersion, Requester);
        WaitForTheDispatcher(page);
        var ignored = Runner.CallsTo<ChangeRequestRuns, ChangeRequestListDto>().Count;
        RequestEvents.PublishRequestChanged(RequestId + 1, RequestVersion + 1, Requester);

        page.WaitForAssertion(() => Assert.IsEmpty(page.FindAll(ReadyItems)));
        Assert.AreEqual(1, ignored, "The version the list shows reads nothing.");
    }

    [TestMethod]
    public void AnOpenRequestPageShowsRunAfterAnotherPersonsMarkAsRunWithoutAReload()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved, mayMarkRun: true));
        using var context = CreateContext();
        var page = RenderDetail(context);
        Assert.HasCount(1, page.FindAll(MarkRun), "Arranged: the approver is offered Mark as run.");
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Run, mayMarkRun: true));

        RequestEvents.PublishRequestChanged(RequestId, RequestVersion + 1, Requester);

        page.WaitForAssertion(() => Assert.AreEqual("Run", page.Find($"[data-testid={TestIds.RequestStatus}]").TextContent.Trim()));
        Assert.IsEmpty(page.FindAll(MarkRun));
    }

    private static ChangeRequestSummaryDto Ready(int changeRequestId) =>
        Page(status: ChangeRequestStatus.Approved).Request.Summary with { ChangeRequestId = changeRequestId };
}
