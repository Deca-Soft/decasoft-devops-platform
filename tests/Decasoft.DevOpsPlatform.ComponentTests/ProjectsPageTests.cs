using AngleSharp.Dom;
using Bunit;
using Bunit.Rendering;
using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.ComponentTests;

[TestClass]
public sealed class ProjectsPageTests : ComponentTest
{
    private const string Dialogs = $"[data-testid={TestIds.ProjectsDialog}]";
    private const int BillingVersion = 4;
    private static readonly Guid Subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid MemberObjectId = Guid.Parse("00000000-0000-0000-0000-0000000000d1");

    public ProjectsPageTests()
    {
        Runner.Answer<ProjectAdministration, ProjectsOverviewDto>(Overview());
        Runner.Complete<ProjectAdministration>();
    }

    [TestMethod]
    [DataRow($"[data-testid={TestIds.ProjectsNew}]", null)]
    [DataRow("[aria-label='Rename Billing']", null)]
    [DataRow("[aria-label='Remove Ada Lovelace']", null)]
    [DataRow($"[data-testid={TestIds.ProjectAddMember}]", null)]
    [DataRow("[aria-label='Actions for Billing']", "Rename")]
    public void ASecondClickWhileADialogIsOpenOpensNoSecondDialogAndTheTriggerOpensOneAgainOnceItCloses(string trigger, string? menuItem)
    {
        using var context = CreateContext();
        var page = RenderPage(context);

        Trigger(page, trigger, menuItem).Click();
        page.WaitForElement(Dialogs);
        Trigger(page, trigger, menuItem).Click();
        WaitForTheDispatcher(page);

        Assert.HasCount(1, page.FindAll(Dialogs));
        FooterButton(page, "Cancel").Click();
        WaitForTheDispatcher(page);
        Assert.IsEmpty(page.FindAll(Dialogs));
        Trigger(page, trigger, menuItem).Click();
        WaitForTheDispatcher(page);
        Assert.HasCount(1, page.FindAll(Dialogs));
    }

    [TestMethod]
    [DataRow("[aria-label='Remove Ada Lovelace']", "Remove member")]
    [DataRow("[aria-label='Remove Billing test']", "Remove environment")]
    [DataRow("[aria-label='Delete project Empty']", "Delete project")]
    public void EnterOnAConfirmationWithoutFieldsConfirmsNothingAndLeavesItOpen(string trigger, string confirm)
    {
        using var context = CreateContext();
        var page = RenderPage(context);
        page.Find(trigger).Click();
        Assert.IsNotNull(FooterButton(page, confirm));

        PressEnter(page);

        Assert.IsEmpty(Runner.CommandsRunOn<ProjectAdministration>(), "Enter must not run the confirmation's command.");
        Assert.HasCount(1, page.FindAll(Dialogs));
    }

    // Proves Enter reaches Fluent's shortcut in this test, so the confirmation test above can't pass for want of a key press.
    [TestMethod]
    public void EnterInADialogWithFieldsSavesIt()
    {
        using var context = CreateContext();
        var page = RenderPage(context);
        page.Find("[aria-label='Rename Billing']").Click();

        PressEnter(page);

        var call = Assert.ContainsSingle(Runner.CommandsRunOn<ProjectAdministration>());
        var rename = Assert.ContainsSingle(call.Captured.OfType<RenameProjectCommand>());
        Assert.AreEqual(1, rename.ProjectId);
        Assert.AreEqual(BillingVersion, rename.ExpectedVersion);
        Assert.AreEqual("Billing", rename.Name);
        Assert.IsEmpty(page.FindAll(Dialogs));
    }

    [TestMethod]
    public void WithNoProjectsThePageSaysSoAndShowsNoCard()
    {
        Runner.Answer<ProjectAdministration, ProjectsOverviewDto>(Overview(projects: []));
        using var context = CreateContext();

        var page = RenderPage(context);

        var empty = page.Find($"[data-testid={TestIds.ProjectsEmpty}]");
        Assert.AreEqual("No projects yet", empty.QuerySelector("h2")?.TextContent);
        Assert.AreEqual("status", empty.GetAttribute("role"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.ProjectCard}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.ProjectsError}]"));
    }

    [TestMethod]
    public void AListThatFailsToLoadShowsTheErrorBarWithoutItsCauseAndNoEmptyState()
    {
        Runner.Fail<ProjectAdministration, ProjectsOverviewDto>(new TimeoutException("Server=sql-test; the database did not answer."));
        using var context = CreateContext();

        var page = RenderPage(context);

        var error = page.Find($"[data-testid={TestIds.ProjectsError}]");
        Assert.IsTrue(Runner.WasCalled<ProjectAdministration, ProjectsOverviewDto>());
        Assert.AreEqual("The projects couldn't be loaded. Try again in a moment.", error.TextContent.Trim());
        Assert.AreEqual("alert", error.GetAttribute("role"));
        Assert.DoesNotContain("Server=", page.Markup);
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.ProjectsEmpty}]"), "A list that never loaded isn't an empty one.");
    }

    private static IRenderedComponent<ContainerFragment> RenderPage(BunitContext context)
    {
        // In a browser Fluent's script answers whether the key press belongs to the dialog; Loose mode would answer false.
        context.JSInterop.Setup<bool>("Microsoft.FluentUI.Blazor.Components.Dialog.ShouldHandleShortcut", _ => true).SetResult(true);
        return context.Render(builder =>
        {
            builder.OpenComponent<FluentDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<Projects>(1);
            builder.CloseComponent();
        });
    }

    private static IElement Trigger(IRenderedComponent<ContainerFragment> page, string selector, string? menuItem) =>
        menuItem is null
            ? page.Find(selector)
            : page.FindAll($"{selector} button").Single(item => item.TextContent.Trim() == menuItem);

    // The click that opens the dialog may still be waiting for the dispatcher. A key press lost or failed there must fail the test,
    // or "Enter confirmed nothing" would pass without Enter.
    private static void PressEnter(IRenderedComponent<ContainerFragment> page) =>
        Assert.IsTrue(
            page.WaitForElement(Dialogs).KeyDownAsync(new KeyboardEventArgs { Key = "Enter", Code = "Enter" }).Wait(BunitContext.DefaultWaitTimeout),
            "The page did not finish handling Enter.");

    // Fluent renders the footer outside the dialog's own content, so its buttons are looked for in the dialog element around it.
    // The click that opens the dialog may still be waiting for the dispatcher.
    private static IElement FooterButton(IRenderedComponent<ContainerFragment> page, string text) =>
        page.WaitForElement(Dialogs).Closest("fluent-dialog")!.QuerySelectorAll("fluent-button").Single(button => button.TextContent.Trim() == text);

    private static ProjectsOverviewDto Overview(IReadOnlyList<ProjectDto>? projects = null) => new(
        Projects: projects ?? [new ProjectDto(ProjectId: 1, Version: BillingVersion, Key: "billing", Name: "Billing"), new ProjectDto(ProjectId: 2, Version: 1, Key: "empty", Name: "Empty")],
        Environments: projects is null
            ? [new ProjectEnvironmentDto(EnvironmentId: 1, Version: 1, ProjectId: 1, "Billing test", Subscription, "rg-billing", EnvironmentKind.Test, IsProduction: false, Scanned: true)]
            : [],
        Members: projects is null ? [new ProjectMemberDto(ProjectMemberId: 1, Version: 1, ProjectId: 1, MemberObjectId, "Ada Lovelace", "ada@example.test")] : [],
        UnmappedGroups: [],
        MoreThanListed: false,
        MoreUnmappedThanListed: false);
}
