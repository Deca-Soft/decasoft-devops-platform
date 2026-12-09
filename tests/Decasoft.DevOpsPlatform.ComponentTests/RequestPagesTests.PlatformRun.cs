using Bunit;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// DOP-170: Run on the request page, offered only as the service's access answer allows, behind its confirmation.
public sealed partial class RequestPagesTests
{
    private const string PlatformRun = $"[data-testid={TestIds.RequestPlatformRun}]";

    [TestMethod]
    public void RunIsOfferedNextToMarkAsRunWhenTheServiceSaysTheReaderMayRun()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved, mayMarkRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(ExecutionOn: true, MayRun: true));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual("Run", page.Find(PlatformRun).TextContent.Trim());
        Assert.AreEqual("outline", page.Find(MarkRun).GetAttribute("appearance"));
        Assert.Contains("Azure still matches the approved preview", page.Find($"[data-testid={TestIds.RequestRunNote}]").TextContent);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    public void RunIsNotOfferedWhileTheSwitchIsOffOrToAnyoneTheServiceWouldRefuse(bool executionOn, bool mayRun)
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved, mayMarkRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(executionOn, mayRun));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll(PlatformRun));
        Assert.AreEqual("Mark as run", page.Find(MarkRun).TextContent.Trim());
    }

    [TestMethod]
    public void TheRunAccessIsAskedOnlyForAnApprovedRequest()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Submitted));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll(PlatformRun));
        Assert.IsFalse(Runner.WasCalled<ChangeRequestPlatformRuns, PlatformRunAccess>());
    }

    [TestMethod]
    public void RunConfirmedSendsTheShownVersionAndBundleWithANewKey()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved, mayMarkRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(ExecutionOn: true, MayRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunOutcome>(PlatformRunOutcome.Succeeded);
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find(PlatformRun).Click();
        Assert.Contains("Azure still matches the approved preview", page.WaitForElement(Dialogs).TextContent);
        Assert.IsEmpty(Runner.CallsTo<ChangeRequestPlatformRuns, PlatformRunOutcome>(), "Nothing is sent before the confirmation.");
        FooterButton(page, "Run").Click();
        WaitForTheDispatcher(page);

        var command = Assert.ContainsSingle(Runner.CallsTo<ChangeRequestPlatformRuns, PlatformRunOutcome>()).Captured.OfType<RunRequestCommand>().Single();
        Assert.AreEqual($"{RequestId}|{RequestVersion}|{Page().Request.Versions[^1].BundleHash}", $"{command.ChangeRequestId}|{command.ExpectedVersion}|{command.BundleHash}");
        Assert.AreNotEqual(Guid.Empty, command.CommandKey);
        page.WaitForAssertion(() => Assert.Contains("Deployed", page.Find($"[data-testid={TestIds.RequestNotice}]").TextContent));
    }

    [TestMethod]
    public void ARunTheServiceRefusesSaysWhyInTheDialog()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved, mayMarkRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(ExecutionOn: true, MayRun: true));
        Runner.Fail<ChangeRequestPlatformRuns, PlatformRunOutcome>(new DomainException(PlatformRunCodes.ResourceExists, DomainErrorKind.Rule, "A resource exists."));
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find(PlatformRun).Click();
        FooterButton(page, "Run").Click();
        WaitForTheDispatcher(page);

        Assert.AreEqual(DomainErrorTranslator.Describe(PlatformRunCodes.ResourceExists), page.Find($"{Dialogs} [role=alert]").TextContent.Trim());
        Assert.AreEqual("Approved", page.Find($"[data-testid={TestIds.RequestStatus}]").TextContent.Trim());
    }
}
