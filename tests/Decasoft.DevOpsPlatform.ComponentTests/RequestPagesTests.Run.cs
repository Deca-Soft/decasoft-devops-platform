using Bunit;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// The request page's run panel (DOP-190): Mark as run, offered as the service allows it, behind its confirmation.
public sealed partial class RequestPagesTests
{
    private const string MarkRun = $"[data-testid={TestIds.RequestMarkRun}]";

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
}
