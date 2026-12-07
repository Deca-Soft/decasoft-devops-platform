using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Projects;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class ScopeTests : BrowserTest
{
    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task ARequesterSeesOnlyTheGroupsOfTheirProject(int width)
    {
        var page = await OpenScreenAsync(Screen.InventoryScopeRequester, width);

        await Expect(InventoryItem(page, SeededResources[0])).ToHaveCountAsync(1);
        await AssertStaysAbsentAsync(InventoryItem(page, OtherProjectResource), TimeSpan.FromSeconds(1));
        await AssertStaysAbsentAsync(InventoryItem(page, UnmappedResource), TimeSpan.FromSeconds(1));
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AnApproverSeesEveryMappedGroupAndNoUnmappedOne(int width)
    {
        var page = await OpenScreenAsync(Screen.InventoryScopeApprover, width);

        await Expect(InventoryItem(page, OtherProjectResource)).ToHaveCountAsync(1);
        await AssertStaysAbsentAsync(InventoryItem(page, UnmappedResource), TimeSpan.FromSeconds(1));
        await AssertStaysAbsentAsync(page.GetByTestId(TestIds.InventoryUnmapped).Locator("visible=true"), TimeSpan.FromSeconds(1));
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AnAdminAlsoSeesUnmappedGroupsWithAnUnmappedChipOnTheirRow(int width)
    {
        var page = await OpenScreenAsync(Screen.InventoryScopeAdmin, width);

        var unmapped = InventoryItem(page, UnmappedResource);
        await Expect(unmapped.GetByTestId(TestIds.InventoryUnmapped)).ToBeVisibleAsync();
        await Expect(unmapped.GetByTestId(TestIds.InventoryUnmapped)).ToHaveTextAsync("Unmapped");
        await Expect(page.GetByTestId(TestIds.InventoryUnmapped).Locator("visible=true")).ToHaveCountAsync(1);
        await Expect(InventoryItem(page, OtherProjectResource)).ToHaveCountAsync(1);
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AViewerInNoProjectSeesAnEmptyInventoryThatSaysWhy(int width)
    {
        var page = await OpenScreenAsync(Screen.InventoryEmpty, width);

        await Expect(page.GetByTestId(TestIds.InventoryEmpty)).ToContainTextAsync("You aren't in any project yet");
        await Expect(page.GetByTestId(TestIds.InventoryEmpty)).ToContainTextAsync("Ask an Admin to add you to a project.");
        await AssertStaysAbsentAsync(InventoryItem(page, SeededResources[0]), TimeSpan.FromSeconds(1));
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AnAdminMapsAnUnmappedGroupInADialogAndItsChipGoes(int width)
    {
        var page = await OpenScreenAsync(Screen.ProjectsDialog, width);
        var billing = ProjectCard(page, "billing");
        var dialog = ProjectsDialog(page);

        await Expect(dialog).ToContainTextAsync("Project key: billing");
        await FillAsync(dialog, 0, "Sandbox");
        await FillAsync(dialog, 1, WebTests.InMemoryInventory.Subscription.ToString("D"));
        await FillAsync(dialog, 2, "rg-sandbox");
        await FooterButton(dialog, "Add environment").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(billing.GetByTestId(TestIds.ProjectEnvironment).Filter(new() { HasText = "rg-sandbox" })).ToHaveCountAsync(1);
        Assert.AreEqual("project.environment_added", Inventory.Audit[^1].Action);
        await page.GotoAsync(new Uri(Host.Root, "inventory").AbsoluteUri);
        await WaitForInventoryRowsAsync(page, SeededResources.Length + 2);
        await AssertStaysAbsentAsync(page.GetByTestId(TestIds.InventoryUnmapped), TimeSpan.FromSeconds(1));
    }

    [TestMethod]
    public async Task OnlyAnAdminIsOfferedTheProjectsPage()
    {
        var page = await OpenScreenAsync(Screen.InventoryScopeApprover, DesktopWidth);

        await AssertStaysAbsentAsync(NavLink(page, "Projects"), TimeSpan.FromSeconds(1));
        await page.GotoAsync(new Uri(Host.Root, "projects").AbsoluteUri);
        await WaitForPathAsync(page, "/access-denied");
        await Expect(page.GetByTestId(TestIds.AccessDeniedTitle)).ToBeVisibleAsync();
        await AssertStaysAbsentAsync(page.GetByTestId(TestIds.ProjectCard), TimeSpan.FromSeconds(1));
    }

    [TestMethod]
    public async Task ADialogLeftBlankMarksEveryFieldAndSavesNothing()
    {
        var page = await OpenScreenAsync(Screen.ProjectsDialog, DesktopWidth);
        var dialog = ProjectsDialog(page);
        var environments = Inventory.Projects.Environments.Count;

        await FillAsync(dialog, 1, "not-a-guid");
        await FooterButton(dialog, "Add environment").ClickAsync();

        await Expect(dialog).ToContainTextAsync(ProjectsViewModelMapper.EnvironmentNameInvalid);
        await Expect(dialog).ToContainTextAsync("Enter the subscription ID, a GUID");
        await Expect(dialog).ToContainTextAsync("Enter a resource group name of 1 to 90");
        Assert.HasCount(environments, Inventory.Projects.Environments);
        Assert.IsFalse(Inventory.Audit.Any(entry => entry.Action == "project.environment_added"));
    }

    [TestMethod]
    public async Task AGroupTheProjectAlreadyMapsIsRefusedUnderItsFieldAndTheDialogStaysOpen()
    {
        var page = await OpenScreenAsync(Screen.ProjectsDialog, DesktopWidth);
        var dialog = ProjectsDialog(page);
        var environments = Inventory.Projects.Environments.Count;

        await FillAsync(dialog, 0, "Again");
        await FillAsync(dialog, 1, WebTests.InMemoryInventory.Subscription.ToString("D"));
        await FillAsync(dialog, 2, "RG-BILLING");
        await FooterButton(dialog, "Add environment").ClickAsync();

        await Expect(dialog).ToContainTextAsync("That resource group already belongs to an environment of this project.");
        Assert.HasCount(environments, Inventory.Projects.Environments);
        await FooterButton(dialog, "Cancel").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task ASharedGroupIsMarkedOnBothEnvironmentsAndBothCardsWithTheOtherProject(int width)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        var platform = ProjectCard(page, "platform");
        var billing = ProjectCard(page, "billing");

        await Expect(platform.GetByTestId(TestIds.ProjectHasSharedGroups)).ToBeVisibleAsync();
        await Expect(platform.GetByTestId(TestIds.ProjectHasSharedGroups)).ToHaveTextAsync("Has shared groups");
        await Expect(platform.GetByTestId(TestIds.ProjectHasSharedGroups)).ToHaveAttributeAsync("title", "Shares resource groups with billing");
        await Expect(billing.GetByTestId(TestIds.ProjectHasSharedGroups)).ToHaveAttributeAsync("title", "Shares resource groups with platform");
        var platformShared = EnvironmentRow(platform, "rg-test").GetByTestId(TestIds.ProjectSharedGroup);
        await Expect(platformShared).ToBeVisibleAsync();
        await Expect(platformShared).ToHaveTextAsync("Shared group");
        await Expect(platformShared).ToHaveAttributeAsync("title", "Also used by billing");
        await Expect(EnvironmentRow(billing, "rg-test").GetByTestId(TestIds.ProjectSharedGroup)).ToHaveAttributeAsync("title", "Also used by platform");
        await Expect(EnvironmentRow(billing, "rg-billing").GetByTestId(TestIds.ProjectSharedGroup)).ToHaveCountAsync(0);
        await Expect(billing).ToContainTextAsync("No members yet: only approvers and Admins see this project's resources, and members of the projects it shares groups with see those groups.");
    }

    [TestMethod]
    public async Task RemovingAMemberOfAProjectThatSharesAGroupSaysTheyMayStillSeeThatGroup()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        var member = ProjectCard(page, "platform").GetByTestId(TestIds.ProjectMember).Filter(new() { HasText = ViewerObjectId.ToString("D") });

        await member.Locator("fluent-button").Filter(new() { HasText = "Remove" }).ClickAsync();

        var dialog = ProjectsDialog(page);
        await Expect(dialog).ToContainTextAsync(
            $"{ViewerObjectId:D} stops being a member of platform (key platform) and stops seeing its resources, except those in groups it shares with another project they're a member of.");
        await FooterButton(dialog, "Cancel").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AnAdminSeesASharedGroupOnItsInventoryRowsWithTheProjectsNamed(int width)
    {
        var page = await OpenScreenAsync(Screen.InventoryScopeAdmin, width);

        var shared = InventoryItem(page, SeededResources[0]).GetByTestId(TestIds.InventoryShared);
        await Expect(shared).ToBeVisibleAsync();
        await Expect(shared).ToHaveTextAsync("Shared group");
        await Expect(shared).ToHaveAttributeAsync("title", "Used by billing and platform");
        await Expect(page.GetByTestId(TestIds.InventoryShared).Locator("visible=true")).ToHaveCountAsync(SeededResources.Length);
        await Expect(InventoryItem(page, OtherProjectResource).GetByTestId(TestIds.InventoryShared)).ToHaveCountAsync(0);
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task ARequesterSeesASharedGroupMarkedWithNoProjectName(int width)
    {
        var page = await OpenScreenAsync(Screen.InventoryScopeRequester, width);

        await Expect(InventoryItem(page, SeededResources[0]).GetByTestId(TestIds.InventoryShared)).ToBeVisibleAsync();
        await Expect(page.GetByTestId(TestIds.InventoryShared).Locator("visible=true")).ToHaveCountAsync(SeededResources.Length);
        var titles = await page.GetByTestId(TestIds.InventoryShared).EvaluateAllAsync<string[]>("badges => badges.map(badge => badge.getAttribute('title'))");
        Assert.HasCount(2 * SeededResources.Length, titles, "A chip in the grid and one on the card for each row.");
        Assert.IsTrue(titles.All(title => title == "Also used by other projects"), string.Join(Environment.NewLine, titles));
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task RemovingAMemberIsConfirmedInADialogThatNamesWhoGoes(int width)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        var member = ProjectCard(page, "platform").GetByTestId(TestIds.ProjectMember).Filter(new() { HasText = ViewerObjectId.ToString("D") });

        if (IsPhone(page))
        {
            await member.GetByTestId(TestIds.ProjectActions).ClickAsync();
            await page.Locator(".overflow-panel:popover-open").GetByRole(AriaRole.Button, new() { Name = "Remove", Exact = true }).ClickAsync();
        }
        else
        {
            await member.Locator("fluent-button").Filter(new() { HasText = "Remove" }).ClickAsync();
        }

        var dialog = ProjectsDialog(page);
        await Expect(dialog).ToContainTextAsync($"{ViewerObjectId:D} stops being a member of platform (key platform)");
        await FooterButton(dialog, "Remove member").ClickAsync();

        await Expect(member).ToHaveCountAsync(0);
        Assert.AreEqual("project.member_removed", Inventory.Audit[^1].Action);
    }

    [TestMethod]
    public async Task AProjectWithEnvironmentsIsNotOfferedForDeletion()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);

        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Delete project");

        var dialog = ProjectsDialog(page);
        await Expect(dialog).ToContainTextAsync("billing (key billing) still has 2 environments and 0 members. Remove them before you delete the project.");
        await AssertStaysAbsentAsync(FooterButton(dialog, "Delete project"), TimeSpan.FromSeconds(1));
        await FooterButton(dialog, "Close").ClickAsync();
        await Expect(page.GetByTestId(TestIds.ProjectCard)).ToHaveCountAsync(2);
    }

    private static ILocator EnvironmentRow(ILocator card, string resourceGroup) =>
        card.GetByTestId(TestIds.ProjectEnvironment).Filter(new() { HasText = $"{resourceGroup} · subscription" });

    // The Fluent text input keeps its native input in its open shadow root; the value reaches the circuit on change, at blur.
    private static async Task FillAsync(ILocator form, int field, string value)
    {
        var input = form.Locator("fluent-text-input").Nth(field).Locator("input");
        await input.FillAsync(value);
        await input.BlurAsync();
    }

    private static ILocator FooterButton(ILocator dialog, string text) =>
        dialog.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex($@"^\s*{Regex.Escape(text)}\s*$") });
}
