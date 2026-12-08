using Bunit;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// DOP-213: the new request form asks Azure whether a storage name is free when the name field loses focus, and Create asks again.
public sealed partial class RequestPagesTests
{
    [TestMethod]
    public void AStorageNameAzureHasInUseSaysSoUnderTheFieldWhenTheFieldLosesFocus()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        Runner.Answer<RequestNameChecks, NameCheckResult>(NameCheckResult.InUse);
        using var context = CreateContext();
        var page = FormWithName(context, "stbilling01");

        page.Find($"[data-testid={TestIds.RequestInstanceField}]").FocusOut();
        WaitForTheDispatcher(page);

        Assert.AreEqual("This name is already in use in Azure. Choose a different one.", NameMessage(page).TextContent.Trim());
        Assert.Contains("var(--error)", MessageIcon(page));
        var asked = Assert.ContainsSingle(Runner.CallsTo<RequestNameChecks, NameCheckResult>()).Captured;
        Assert.Contains("stbilling01", asked.OfType<string>());
        Assert.Contains(2, asked.OfType<int>());
        Assert.IsFalse(Runner.WasCalled<ChangeRequestDrafts, int>(), "Nothing is created by the check.");
    }

    [TestMethod]
    public void AStorageNameNobodyCouldCheckSaysCreateChecksItAgain()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        Runner.Answer<RequestNameChecks, NameCheckResult>(NameCheckResult.NotChecked(NameCheckFailureCodes.NoAnswer));
        using var context = CreateContext();
        var page = FormWithName(context, "stbilling01");

        page.Find($"[data-testid={TestIds.RequestInstanceField}]").FocusOut();
        WaitForTheDispatcher(page);

        Assert.AreEqual("This name couldn't be checked in Azure yet. Create checks it again.", NameMessage(page).TextContent.Trim());
        Assert.Contains("var(--warning)", MessageIcon(page));
    }

    [TestMethod]
    public void ANameNotYetTypedInFullIsNotSentToAzure()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        Runner.Answer<RequestNameChecks, NameCheckResult>(NameCheckResult.InUse);
        using var context = CreateContext();
        var page = FormWithName(context, "st");

        page.Find($"[data-testid={TestIds.RequestInstanceField}]").FocusOut();
        WaitForTheDispatcher(page);

        Assert.IsFalse(Runner.WasCalled<RequestNameChecks, NameCheckResult>());
    }

    [TestMethod]
    public void TypingAnotherNameClearsTheInUseMessage()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        Runner.Answer<RequestNameChecks, NameCheckResult>(NameCheckResult.InUse);
        using var context = CreateContext();
        var page = FormWithName(context, "stbilling01");
        page.Find($"[data-testid={TestIds.RequestInstanceField}]").FocusOut();
        WaitForTheDispatcher(page);

        page.Find("[data-field='accountName']").Change("stbilling02");
        WaitForTheDispatcher(page);

        Assert.DoesNotContain("var(--error)", MessageIcon(page));
    }

    [TestMethod]
    public void ACreateRefusedForANameInUseSaysSoUnderTheFieldAndSavesNoVersion()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        Runner.Fail<ChangeRequestDrafts, int>(new DomainException(ChangeRequestErrorCodes.NameInUse, DomainErrorKind.Conflict, "The name is already in use in Azure."));
        using var context = CreateContext();
        var page = FormWithName(context, "stbilling01");

        page.Find($"[data-testid={TestIds.NewRequestCreate}]").Click();
        WaitForTheDispatcher(page);

        Assert.AreEqual("This name is already in use in Azure. Choose a different one.", NameMessage(page).TextContent.Trim());
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.NewRequestError}]"));
        Assert.IsFalse(Runner.WasCalled<RequestPreviews, int>());
        Assert.IsFalse(NameField(page).HasAttribute("disabled"), "The name can be changed and the request created again.");
    }

    [TestMethod]
    public void ACreateWhoseNameCouldNotBeCheckedSaysNothingWasSaved()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(Form());
        Runner.Fail<ChangeRequestDrafts, int>(new DomainException(ChangeRequestErrorCodes.NameNotChecked, DomainErrorKind.Conflict, "The name couldn't be checked in Azure."));
        using var context = CreateContext();
        var page = FormWithName(context, "stbilling01");

        page.Find($"[data-testid={TestIds.NewRequestCreate}]").Click();
        WaitForTheDispatcher(page);

        Assert.AreEqual(
            "The name couldn't be checked in Azure, so the request wasn't created. Try again in a moment.",
            page.Find($"[data-testid={TestIds.NewRequestError}]").TextContent.Trim());
        Assert.IsFalse(Runner.WasCalled<RequestPreviews, int>());
    }

    private static IRenderedComponent<NewRequest> FormWithName(BunitContext context, string name)
    {
        var page = context.Render<NewRequest>();
        page.Find($"[data-testid={TestIds.NewRequestProject}]").Change("1");
        page.WaitForElement($"[data-testid={TestIds.NewRequestEnvironment}] option[value='2']");
        page.Find($"[data-testid={TestIds.NewRequestEnvironment}]").Change("2");
        page.WaitForElement("[data-field='accountName']").Change(name);
        WaitForTheDispatcher(page);
        return page;
    }

    private static AngleSharp.Dom.IElement NameField(IRenderedComponent<NewRequest> page) => page.Find("[data-field='accountName']");

    private static AngleSharp.Dom.IElement NameMessage(IRenderedComponent<NewRequest> page) =>
        page.Find($"[data-testid={TestIds.RequestInstanceField}] [slot=message] fluent-text");

    // The library colours the message's icon by its state; the text alone doesn't say whether it is an error.
    private static string MessageIcon(IRenderedComponent<NewRequest> page) =>
        page.FindAll($"[data-testid={TestIds.RequestInstanceField}] [slot=message] svg").SingleOrDefault()?.GetAttribute("style") ?? string.Empty;
}
