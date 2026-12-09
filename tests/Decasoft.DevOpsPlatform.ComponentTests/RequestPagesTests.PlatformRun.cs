using Bunit;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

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
    public void TheRunAccessIsNotAskedForARequestNoPlatformRunCanConcern()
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
        Runner.Complete<ChangeRequestPlatformRuns>();
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find(PlatformRun).Click();
        Assert.Contains("Azure still matches the approved preview", page.WaitForElement(Dialogs).TextContent);
        Assert.IsEmpty(Runner.CommandsRunOn<ChangeRequestPlatformRuns>(), "Nothing is sent before the confirmation.");
        FooterButton(page, "Run").Click();
        WaitForTheDispatcher(page);

        var command = Assert.ContainsSingle(Runner.CommandsRunOn<ChangeRequestPlatformRuns>()).Captured.OfType<RunRequestCommand>().Single();
        Assert.AreEqual($"{RequestId}|{RequestVersion}|{Page().Request.Versions[^1].BundleHash}", $"{command.ChangeRequestId}|{command.ExpectedVersion}|{command.BundleHash}");
        Assert.AreNotEqual(Guid.Empty, command.CommandKey);
        page.WaitForAssertion(() => Assert.StartsWith("Run queued: the platform deploys version 1.", page.Find($"[data-testid={TestIds.RequestNotice}]").TextContent.Trim()));
    }

    [TestMethod]
    public void ARunTheServiceRefusesSaysWhyInTheDialog()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved, mayMarkRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(ExecutionOn: true, MayRun: true));
        Runner.FailCommand<ChangeRequestPlatformRuns>(new DomainException(PlatformRunCodes.ResourceExists, DomainErrorKind.Rule, "A resource exists."));
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find(PlatformRun).Click();
        FooterButton(page, "Run").Click();
        WaitForTheDispatcher(page);

        Assert.AreEqual(DomainErrorTranslator.Describe(PlatformRunCodes.ResourceExists), page.Find($"{Dialogs} [role=alert]").TextContent.Trim());
        Assert.AreEqual("Approved", page.Find($"[data-testid={TestIds.RequestStatus}]").TextContent.Trim());
    }

    [TestMethod]
    public void AnUnexpectedFailureOfRunSaysItsResultIsNotKnownYetNeverToTryAgain()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved, mayMarkRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(ExecutionOn: true, MayRun: true));
        Runner.FailCommand<ChangeRequestPlatformRuns>(new TimeoutException("The answer was lost."));
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find(PlatformRun).Click();
        FooterButton(page, "Run").Click();
        WaitForTheDispatcher(page);

        var said = page.Find($"{Dialogs} [role=alert]").TextContent.Trim();
        Assert.AreEqual(DomainErrorTranslator.Describe(PlatformRunCodes.ResultUnknown), said);
        Assert.DoesNotContain("couldn't be saved", said);
    }

    [TestMethod]
    public void BackFromMicrosoftForRunTheRunDialogOpensAgainAndSaysSo()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved, mayMarkRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(ExecutionOn: true, MayRun: true));
        using var context = CreateContext();
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"requests/{RequestId}?{StepUpLink.OutcomeParameter}={StepUpLink.Verified}");

        var page = RenderDetail(context);

        var message = page.WaitForElement(Dialogs).TextContent;
        Assert.Contains("The platform deploys version 1", message);
        Assert.Contains("You're back from Microsoft. Confirm to run.", message);
        Assert.IsEmpty(Runner.CommandsRunOn<ChangeRequestPlatformRuns>(), "Back from Microsoft, the Admin confirms again; nothing is sent yet.");
    }

    [TestMethod]
    public void WhileThePlatformRunsTheRequestThePanelSaysSoAndOffersNoVerifyAgain()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Run, mayMarkRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(
            ExecutionOn: true, MayRun: false, LatestRun: new PlatformRunDto(1, 1, PlatformRunStatus.Running, DeploymentSent: true, Outcome: null, AzureErrorCode: null)));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var state = page.Find($"[data-testid={TestIds.RequestPlatformRunState}]");
        Assert.AreEqual("Azure is deploying v1. This page shows Azure's answer when it comes.", state.TextContent.Trim());
        Assert.AreEqual("info", state.GetAttribute("intent"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestVerifyAgain}]"));
        Assert.DoesNotContain("marked as run", page.Find($"[data-testid={TestIds.RequestRun}]").TextContent);
    }

    [TestMethod]
    public void TheJobTakingTheRunMovesAnOpenPageFromQueuedToSendingWithoutARefresh()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Run, mayMarkRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(
            ExecutionOn: true, MayRun: false, LatestRun: new PlatformRunDto(1, 1, PlatformRunStatus.Queued, DeploymentSent: false, Outcome: null, AzureErrorCode: null)));
        using var context = CreateContext();
        var page = RenderDetail(context);
        Assert.StartsWith("The platform's run of v1 is queued.", page.Find($"[data-testid={TestIds.RequestPlatformRunState}]").TextContent.Trim());
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(
            ExecutionOn: true, MayRun: false, LatestRun: new PlatformRunDto(1, 1, PlatformRunStatus.Running, DeploymentSent: false, Outcome: null, AzureErrorCode: null)));

        RequestEvents.PublishVerificationChanged(RequestId);

        page.WaitForAssertion(() => Assert.StartsWith(
            "The platform is sending v1 to Azure.", page.Find($"[data-testid={TestIds.RequestPlatformRunState}]").TextContent.Trim()));
    }

    [TestMethod]
    [DataRow(PlatformRunCodes.AzureRefused, ChangeRequestStatus.Approved, "AuthorizationFailed","Azure refused the deployment of v1 before changing anything (AuthorizationFailed)")]
    [DataRow(PlatformRunCodes.IdentityUnavailable, ChangeRequestStatus.Approved, null, "The platform's deployment identity couldn't sign in, so nothing reached Azure")]
    [DataRow(PlatformRunCodes.DeploymentFailed, ChangeRequestStatus.Failed, "QuotaExceeded", "The deployment of v1 failed in Azure (QuotaExceeded).")]
    public void ARunThatDidNotSucceedIsSaidInAnErrorBarNeverTheSuccessOne(string outcome, ChangeRequestStatus status, string? azureCode, string said)
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: status, mayMarkRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(
            ExecutionOn: true, MayRun: false, LatestRun: new PlatformRunDto(1, 1, PlatformRunStatus.Finished, DeploymentSent: false, outcome, azureCode)));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var state = page.Find($"[data-testid={TestIds.RequestPlatformRunState}]");
        Assert.StartsWith(said, state.TextContent.Trim());
        Assert.AreEqual("error", state.GetAttribute("intent"));
    }

    [TestMethod]
    public void AnApprovedVersionPreviewedAgainSaysTheRequesterSavesANewVersionInsteadOfOfferingRun()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(status: ChangeRequestStatus.Approved, mayMarkRun: true));
        Runner.Answer<ChangeRequestPlatformRuns, PlatformRunAccess>(new PlatformRunAccess(ExecutionOn: true, MayRun: false, PlatformRunCodes.ApprovedPreviewMissing));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll(PlatformRun));
        Assert.Contains("The requester saves a new version", page.Find($"[data-testid={TestIds.RequestRunNote}]").TextContent);
    }
}
