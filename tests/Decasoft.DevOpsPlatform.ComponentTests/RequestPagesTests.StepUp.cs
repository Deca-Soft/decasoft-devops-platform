using Bunit;
using Bunit.Rendering;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Requests;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// DOP-43: the request page's side of the step-up verification Approve asks for.
public sealed partial class RequestPagesTests
{
    [TestMethod]
    public void TheApproveDialogSaysAVerificationIsAskedOnlyWhenNoneIsHeld()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find($"[data-testid={TestIds.RequestApprove}]").Click();

        var message = page.WaitForElement(Dialogs).TextContent;
        Assert.Contains("Without a verification for this approval in the last five minutes", message);
        Assert.DoesNotContain("Before your approval is recorded, Microsoft asks you", message);
    }

    [TestMethod]
    public void BackFromMicrosoftTheDialogOpensAgainClaimsNoVerificationAndTheOutcomeLeavesTheAddress()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        using var context = CreateContext();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"requests/{RequestId}?{StepUpLink.OutcomeParameter}={StepUpLink.Verified}");

        var page = RenderDetail(context);

        var message = page.WaitForElement(Dialogs).TextContent;
        Assert.Contains("You're back from Microsoft. Confirm to approve.", message);
        Assert.DoesNotContain("verified you", message);
        Assert.EndsWith($"/requests/{RequestId}", navigation.Uri);
    }

    [TestMethod]
    public void AFailedVerificationIsSaidOnceAndLeavesTheAddressSoAReloadDoesNotRepeatIt()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        using var context = CreateContext();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"requests/{RequestId}?{StepUpLink.OutcomeParameter}={StepUpLink.Failed}");

        var page = RenderDetail(context);

        page.WaitForAssertion(() => Assert.Contains("nothing was approved", page.Find($"[data-testid={TestIds.RequestError}]").TextContent));
        Assert.EndsWith($"/requests/{RequestId}", navigation.Uri);
        Assert.IsEmpty(page.FindAll(Dialogs));
    }

    [TestMethod]
    public void BackFromMicrosoftForOneRequestTheInboxsNextRequestOpensNoDialog()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(approvedLatest: true));
        using var context = CreateContext();
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"approvals?request={RequestId}&{StepUpLink.OutcomeParameter}={StepUpLink.Verified}");
        var (dialogs, detail) = RenderDetailOf(context, RequestId);
        detail.WaitForAssertion(() => Assert.IsEmpty(detail.FindAll($"[data-testid={TestIds.RequestApprove}]")), TimeSpan.FromSeconds(5));
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());

        detail.Render(parameters => parameters.Add(p => p.ChangeRequestId, 7));
        detail.WaitForElement($"[data-testid={TestIds.RequestApprove}]");
        WaitForTheDispatcher(detail);

        Assert.IsEmpty(dialogs.FindAll(Dialogs));
    }

    [TestMethod]
    public void AVerificationWithoutASecondFactorOffersVerifyAgainAndLeavesOnlyWhenItIsClicked()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page());
        Runner.FailCommand<ChangeRequestApprovals>(new DomainException(AuthErrorCodes.StepUpWithoutMfa, DomainErrorKind.Forbidden, "No second factor."));
        using var context = CreateContext();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        var page = RenderDetail(context);
        var before = navigation.Uri;
        page.Find($"[data-testid={TestIds.RequestApprove}]").Click();

        FooterButton(page, "Approve v1").Click();
        WaitForTheDispatcher(page);

        var bar = page.Find($"[data-testid={TestIds.RequestError}]");
        Assert.Contains("ask an Admin to require MFA", bar.TextContent);
        Assert.AreEqual(before, navigation.Uri, "Nothing leaves for Microsoft on its own: a tenant without MFA would loop.");
        Assert.IsEmpty(page.FindAll(Dialogs));
        page.Find($"[data-testid={TestIds.RequestStepUpAgain}]").Click();
        Assert.Contains($"{StepUpLink.Path}?{StepUpLink.ActionParameter}=ApproveRequest", navigation.Uri);
    }

    // The request page alone, as the inbox shows it beside its list: the test changes the request it shows.
    private static (IRenderedComponent<FluentDialogProvider> Dialogs, IRenderedComponent<RequestDetail> Detail) RenderDetailOf(BunitContext context, int changeRequestId)
    {
        context.JSInterop.Setup<bool>("Microsoft.FluentUI.Blazor.Components.Dialog.ShouldHandleShortcut", _ => true).SetResult(true);
        var dialogs = context.Render<FluentDialogProvider>();
        return (dialogs, context.Render<RequestDetail>(parameters => parameters.Add(p => p.ChangeRequestId, changeRequestId).Add(p => p.Standalone, false)));
    }
}
