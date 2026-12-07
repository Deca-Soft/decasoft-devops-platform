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

// The page with Fluent's real dialog service and provider, as the host's layout renders them; only the runner is fake.
[TestClass]
public sealed class ProjectsPageTests
{
    private const string AnyDialog = "fluent-dialog";
    private static readonly Guid Subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid MemberObjectId = Guid.Parse("00000000-0000-0000-0000-0000000000d1");

    private readonly FakeOperationRunner runner = new();

    public ProjectsPageTests()
    {
        runner.Answer<ProjectAdministration, ProjectsOverviewDto>(Overview());
        runner.Complete<ProjectAdministration>();
    }

    [TestMethod]
    [DataRow($"[data-testid={TestIds.ProjectsNew}]")]
    [DataRow("fluent-button[aria-label='Rename Billing']")]
    [DataRow("fluent-button[aria-label='Remove Ada Lovelace']")]
    [DataRow($"[data-testid={TestIds.ProjectAddMember}]")]
    [DataRow("[aria-label='Actions for Billing'] .overflow-item")]
    public void ASecondClickWhileADialogIsOpenOpensNoSecondDialogAndTheTriggerOpensOneAgainOnceItCloses(string trigger)
    {
        using var context = PageContext.Create(runner);
        var page = RenderPage(context);

        page.Find(trigger).Click();
        page.Find(trigger).Click();

        Assert.HasCount(1, page.FindAll(AnyDialog));
        FooterButton(page, "Cancel").Click();
        Assert.IsEmpty(page.FindAll(AnyDialog));
        page.Find(trigger).Click();
        Assert.HasCount(1, page.FindAll(AnyDialog));
    }

    [TestMethod]
    [DataRow("fluent-button[aria-label='Remove Ada Lovelace']", "Remove member")]
    [DataRow("fluent-button[aria-label='Remove Billing test']", "Remove environment")]
    [DataRow("fluent-button[aria-label='Delete project Empty']", "Delete project")]
    public void EnterOnAConfirmationWithoutFieldsConfirmsNothingAndLeavesItOpen(string trigger, string confirm)
    {
        using var context = PageContext.Create(runner);
        var page = RenderPage(context);
        page.Find(trigger).Click();
        Assert.IsNotNull(FooterButton(page, confirm));

        PressEnter(page);

        Assert.AreEqual(0, runner.CommandsRunOn<ProjectAdministration>(), "Enter must not run the confirmation's command.");
        Assert.HasCount(1, page.FindAll(AnyDialog));
    }

    // Proves Enter reaches Fluent's shortcut in this test, so the confirmation test above can't pass for want of a key press.
    [TestMethod]
    public void EnterInADialogWithFieldsSavesIt()
    {
        using var context = PageContext.Create(runner);
        var page = RenderPage(context);
        page.Find("fluent-button[aria-label='Rename Billing']").Click();

        PressEnter(page);

        Assert.AreEqual(1, runner.CommandsRunOn<ProjectAdministration>());
        Assert.IsEmpty(page.FindAll(AnyDialog));
    }

    [TestMethod]
    public void WithNoProjectsThePageSaysSoAndShowsNoCard()
    {
        runner.Answer<ProjectAdministration, ProjectsOverviewDto>(Overview(projects: []));
        using var context = PageContext.Create(runner);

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
        runner.Fail<ProjectAdministration, ProjectsOverviewDto>(new TimeoutException("Server=sql-test; the database did not answer."));
        using var context = PageContext.Create(runner);

        var page = RenderPage(context);

        var error = page.Find($"[data-testid={TestIds.ProjectsError}]");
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

    private static void PressEnter(IRenderedComponent<ContainerFragment> page) =>
        page.Find(AnyDialog).KeyDown(new KeyboardEventArgs { Key = "Enter", Code = "Enter" });

    private static IElement FooterButton(IRenderedComponent<ContainerFragment> page, string text) =>
        page.FindAll($"{AnyDialog} [slot=action] fluent-button").Single(button => button.TextContent.Trim() == text);

    private static ProjectsOverviewDto Overview(IReadOnlyList<ProjectDto>? projects = null) => new(
        Projects: projects ?? [new ProjectDto(ProjectId: 1, Version: 1, Key: "billing", Name: "Billing"), new ProjectDto(ProjectId: 2, Version: 1, Key: "empty", Name: "Empty")],
        Environments: projects is null
            ? [new ProjectEnvironmentDto(EnvironmentId: 1, Version: 1, ProjectId: 1, "Billing test", Subscription, "rg-billing", EnvironmentKind.Test, IsProduction: false, Scanned: true)]
            : [],
        Members: projects is null ? [new ProjectMemberDto(ProjectMemberId: 1, Version: 1, ProjectId: 1, MemberObjectId, "Ada Lovelace", "ada@example.test")] : [],
        UnmappedGroups: [],
        MoreThanListed: false,
        MoreUnmappedThanListed: false);
}
