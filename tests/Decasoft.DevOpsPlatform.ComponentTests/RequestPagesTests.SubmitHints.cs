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
    [DataRow(PreviewRunStatus.Queued, "Submit for approval becomes available when the preview finishes.")]
    [DataRow(PreviewRunStatus.Running, "Submit for approval becomes available when the preview finishes.")]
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
}
