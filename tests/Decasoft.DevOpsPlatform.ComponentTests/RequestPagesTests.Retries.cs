using Bunit;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// The run panel's recovery from a failed run (DOP-192): Retry for the people who mark the request as run, Fix as new version for
// the requester, both only while the request is failed.
public sealed partial class RequestPagesTests
{
    private const string Retry = $"[data-testid={TestIds.RequestRetry}]";
    private const string Fix = $"[data-testid={TestIds.RequestFixVersion}]";

    [TestMethod]
    [DataRow(ChangeRequestStatus.Draft)]
    [DataRow(ChangeRequestStatus.Submitted)]
    [DataRow(ChangeRequestStatus.Approved)]
    [DataRow(ChangeRequestStatus.Rejected)]
    [DataRow(ChangeRequestStatus.Cancelled)]
    [DataRow(ChangeRequestStatus.Run)]
    [DataRow(ChangeRequestStatus.Verified)]
    [DataRow(ChangeRequestStatus.Failed)]
    public void RetryAndFixAsNewVersionAreOfferedToTheRequesterOnlyOnAFailedRequest(ChangeRequestStatus status)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: status, mayMarkRun: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var failed = status == ChangeRequestStatus.Failed;
        Assert.AreEqual($"{failed}|{failed}", $"{page.FindAll(Retry).Count == 1}|{page.FindAll(Fix).Count == 1}");
    }

    [TestMethod]
    public void AnApproverWhoIsNotTheRequesterIsOfferedRetryButNotFixAsNewVersion()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: false, status: ChangeRequestStatus.Failed, mayMarkRun: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("Retry", page.Find(Retry).TextContent.Trim());
        Assert.IsEmpty(page.FindAll(Fix));
    }

    [TestMethod]
    public void APersonWhoMayNotMarkTheRequestAsRunIsOfferedNeitherRetryNorFix()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: false, status: ChangeRequestStatus.Failed, mayMarkRun: false));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("0|0", $"{page.FindAll(Retry).Count}|{page.FindAll(Fix).Count}");
    }

    [TestMethod]
    public void RetryConfirmedSendsTheShownVersionWithANewKeyAndReadsTheRequestAgain()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Failed, mayMarkRun: true));
        Runner.Complete<ChangeRequestRuns>();
        using var context = CreateContext();
        var page = RenderDetail(context);
        var reads = Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>().Count;

        page.Find(Retry).Click();
        Assert.Contains("approved again with no new approval", page.WaitForElement(Dialogs).TextContent);
        Assert.IsEmpty(Runner.CommandsRunOn<ChangeRequestRuns>(), "Nothing is sent before the confirmation.");
        FooterButton(page, "Retry").Click();
        WaitForTheDispatcher(page);

        var command = Assert.ContainsSingle(Runner.CommandsRunOn<ChangeRequestRuns>()).Captured.OfType<ChangeRequestStepCommand>().Single();
        Assert.AreEqual($"{RequestId}|{RequestVersion}", $"{command.ChangeRequestId}|{command.ExpectedVersion}");
        Assert.AreNotEqual(Guid.Empty, command.CommandKey);
        Assert.HasCount(reads + 1, Runner.CallsTo<ChangeRequestViews, ChangeRequestPageDto>());
    }

    [TestMethod]
    public void FixAsNewVersionOpensTheParameterEditorThatSavesTheNextVersion()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Failed, mayMarkRun: true));
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find(Fix).Click();

        var editor = page.Find($"[data-testid={TestIds.RequestEdit}]");
        Assert.Contains("Saving makes version 2", editor.TextContent);
        Assert.Contains("needs its own approval", editor.TextContent);
    }
}
