using Bunit;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// DOP-213: a requester's draft whose preview didn't succeed says why Submit isn't there and what to do next.
public sealed partial class RequestPagesTests
{
    private const string SubmitHint = $"[data-testid={TestIds.RequestSubmitHint}]";
    private const string EditParameters = $"[data-testid={TestIds.RequestEditParameters}]";

    [TestMethod]
    public void ARequestersDraftWhosePreviewFailedSaysWhySubmitIsMissingAndMakesEditParametersThePrimaryAction()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(WithPreview(Page(isMine: true, status: ChangeRequestStatus.Draft), Failed("InvalidTemplateDeployment")));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual(
            "Submit for approval becomes available once a preview succeeds. Fix the cause in the preview below with Edit parameters, which saves a new version and previews it.",
            page.Find(SubmitHint).TextContent.Trim());
        Assert.AreEqual("primary", page.Find(EditParameters).GetAttribute("appearance"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestSubmit}]"));
    }

    [TestMethod]
    [DataRow(PreviewRunStatus.NotFinished, "The preview didn't finish. Use Preview again.")]
    public void ADraftWhosePreviewHasNotSucceededSaysWhenSubmitComes(PreviewRunStatus status, string hint)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft, previewStatus: status));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual(hint, page.Find(SubmitHint).TextContent.Trim());
        Assert.AreNotEqual("primary", page.Find(EditParameters).GetAttribute("appearance"));
    }

    // Only a refusal a new version can fix points to Edit parameters; the others say what the preview below says to do.
    [TestMethod]
    [DataRow(PreviewFailureCodes.AzureError, "AuthorizationFailed", "Submit for approval becomes available once a preview succeeds. An Admin must grant the access the preview below names, then use Preview again.")]
    [DataRow(PreviewFailureCodes.AzureError, "LinkedAuthorizationFailed", "Submit for approval becomes available once a preview succeeds. An Admin must grant the access the preview below names, then use Preview again.")]
    [DataRow(PreviewFailureCodes.IdentityUnavailable, null, "Submit for approval becomes available once a preview succeeds. The preview couldn't sign in to Azure: use Preview again later.")]
    [DataRow(PreviewFailureCodes.TimedOut, null, "Submit for approval becomes available once a preview succeeds. Use Preview again.")]
    public void ADraftWhosePreviewFailedForWhatANewVersionCannotFixDoesNotPointToEditParameters(string failureCode, string? azureCode, string hint)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(WithPreview(
            Page(isMine: true, status: ChangeRequestStatus.Draft), Failed(azureCode ?? string.Empty) with { FailureCode = failureCode, AzureErrorCode = azureCode }));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.AreEqual(hint, page.Find(SubmitHint).TextContent.Trim());
        Assert.AreNotEqual("primary", page.Find(EditParameters).GetAttribute("appearance"));
    }

    [TestMethod]
    public void AStorageNameAlreadyTakenInAzureSaysTheNameIsInUseAndThatTheRequestKeepsIt()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(WithPreview(Page(isMine: true, status: ChangeRequestStatus.Draft), Failed(AzureErrorCodes.NameTaken)));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.Contains("This name is already in use in Azure", page.Find($"[data-testid={TestIds.RequestPreviewFailed}]").TextContent);
        Assert.Contains("start a new request with a different name", page.Find(SubmitHint).TextContent);
        Assert.AreNotEqual("primary", page.Find(EditParameters).GetAttribute("appearance"), "A new version can't change the name.");
    }

    [TestMethod]
    [DataRow(false, ChangeRequestStatus.Draft)]
    [DataRow(true, ChangeRequestStatus.Submitted)]
    public void ApproversAndOtherReadersAndASubmittedRequestShowNoSubmitHint(bool isMine, ChangeRequestStatus status)
    {
        Decides(!isMine);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(WithPreview(Page(isMine: isMine, status: status), Failed("InvalidTemplateDeployment")));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll(SubmitHint));
    }

    [TestMethod]
    public void WhileARequestersDraftIsPreviewingOnlyTheActionBarAnnouncesIt()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft, previewStatus: PreviewRunStatus.Running));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var announced = page.FindAll("[role=status]").Where(e => e.TextContent.Contains("Previewing", StringComparison.Ordinal)).ToList();
        Assert.AreEqual(TestIds.RequestSubmitPending, Assert.ContainsSingle(announced).GetAttribute("data-testid"));
        Assert.IsFalse(page.Find($"[data-testid={TestIds.RequestPreviewPending}]").HasAttribute("role"));
    }

    [TestMethod]
    public void WhenTheActionBarHasNoPreviewStatusThePreviewPanelAnnouncesIt()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Approved, previewStatus: PreviewRunStatus.Running));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestSubmitPending}]"));
        Assert.AreEqual("status", page.Find($"[data-testid={TestIds.RequestPreviewPending}]").GetAttribute("role"));
    }

    [TestMethod]
    [DataRow(PreviewRunStatus.Queued)]
    [DataRow(PreviewRunStatus.Running)]
    public void WhileARequestersDraftIsPreviewingTheActionBarSaysSubmitOpensIfItSucceeds(PreviewRunStatus status)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft, previewStatus: status));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var pending = page.Find($"[data-testid={TestIds.RequestActions}] [data-testid={TestIds.RequestSubmitPending}]");
        Assert.AreEqual("Previewing v1 in Azure. Submit for approval opens if it succeeds.", pending.TextContent.Trim());
        Assert.AreEqual("status", pending.GetAttribute("role"));
        Assert.IsTrue(pending.ClassList.Contains("pending"), "The page's pending-note style.");
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestSubmit}]"));
        Assert.IsEmpty(page.FindAll(SubmitHint), "The status in the action bar replaces the hint below it.");
    }

    [TestMethod]
    [DataRow(true, PreviewRunStatus.Failed)]
    [DataRow(true, PreviewRunStatus.NotFinished)]
    [DataRow(true, PreviewRunStatus.Succeeded)]
    [DataRow(false, PreviewRunStatus.Queued)]
    public void NoPreviewingStatusInTheActionBarOnceThePreviewEndedOrOnSomeoneElsesRequest(bool isMine, PreviewRunStatus status)
    {
        Decides(!isMine);
        var draft = Page(isMine: isMine, status: ChangeRequestStatus.Draft, previewStatus: status == PreviewRunStatus.Failed ? PreviewRunStatus.Succeeded : status);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(status == PreviewRunStatus.Failed ? WithPreview(draft, Failed("InvalidTemplateDeployment")) : draft);
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestSubmitPending}]"));
        if (status == PreviewRunStatus.Failed)
        {
            Assert.Contains(
                "Azure refused the preview (InvalidTemplateDeployment). Change the parameters and preview again.",
                page.Find($"[data-testid={TestIds.RequestPreviewFailed}]").TextContent,
                "A failed preview still shows its error.");
        }
    }

    [TestMethod]
    public void TheActionsComeRightAfterTheHeaderBeforeThePreviewAndTheScripts()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(WithPreview(Page(isMine: true, status: ChangeRequestStatus.Draft), Failed("InvalidTemplateDeployment")));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var markup = page.Markup;
        Assert.IsLessThan(markup.IndexOf(TestIds.RequestScripts, StringComparison.Ordinal), markup.IndexOf(TestIds.RequestActions, StringComparison.Ordinal));
        Assert.IsLessThan(markup.IndexOf(TestIds.RequestPreviewFailed, StringComparison.Ordinal), markup.IndexOf(TestIds.RequestActions, StringComparison.Ordinal));
        Assert.IsGreaterThan(markup.IndexOf(TestIds.RequestHeader, StringComparison.Ordinal), markup.IndexOf(TestIds.RequestActions, StringComparison.Ordinal));
    }

    [TestMethod]
    public void TheLockedNameInTheEditorSaysWhyItCanNotChange()
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft));
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find(EditParameters).Click();

        Assert.Contains("The name can't change in a request; it names the deployment.", page.Find($"[data-testid={TestIds.RequestEdit}]").TextContent);
    }
    // Focusing the editor also scrolls it into view: the browser's default when focus() isn't told otherwise.
    [TestMethod]
    [DataRow(ChangeRequestStatus.Draft, TestIds.RequestEditParameters)]
    [DataRow(ChangeRequestStatus.Failed, TestIds.RequestFixVersion)]
    public void OpeningTheParameterEditorMovesFocusToIt(ChangeRequestStatus status, string opener)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: status, mayMarkRun: true));
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find($"[data-testid={opener}]").Click();

        var editor = page.WaitForElement($"[data-testid={TestIds.RequestEdit}]");
        var focused = context.JSInterop.VerifyFocusAsyncInvoke();
        Assert.AreEqual(editor.GetAttribute("blazor:elementReference"), ((Microsoft.AspNetCore.Components.ElementReference)focused.Arguments[0]!).Id);
        Assert.IsFalse((bool)focused.Arguments[1]!, "Not told to keep from scrolling.");
    }
}
