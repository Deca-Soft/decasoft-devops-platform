using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Projects;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class MemberPickerTests : BrowserTest
{
    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AnAdminTypesThreeLettersPicksAPersonAndSeesThemListedByName(int width)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        var billing = ProjectCard(page, "billing");
        await ChooseProjectActionAsync(page, billing, "Add member");
        var dialog = ProjectsDialog(page);
        var search = dialog.GetByTestId(TestIds.MemberSearch);

        await search.FillAsync("an");
        await Task.Delay(PeopleSearchBox.Debounce * 2);
        Assert.IsEmpty(Host.People.Terms, "Two characters never reach the directory.");
        await search.FillAsync("ana");

        var options = dialog.GetByTestId(TestIds.MemberOptions).GetByRole(AriaRole.Option);
        await Expect(options).ToHaveCountAsync(2);
        await Expect(options.First).ToContainTextAsync("Ana Torres");
        await Expect(options.First).ToContainTextAsync("ana.torres@contoso.example");
        await Expect(options.Nth(1)).ToContainTextAsync("Anahí Ruiz");
        await Expect(options.Nth(1)).ToContainTextAsync("anahi.ruiz@contoso.example");
        Assert.AreEqual("ana", Assert.ContainsSingle(Host.People.Terms));
        if (IsPhone(page))
        {
            await options.First.ClickAsync();
        }
        else
        {
            await search.PressAsync("ArrowDown");
            await Expect(search).ToHaveAttributeAsync("aria-activedescendant", (await options.First.GetAttributeAsync("id"))!);
            await Expect(options.First).ToHaveAttributeAsync("aria-selected", "true");
            await search.PressAsync("Enter");
        }

        await Expect(dialog.GetByTestId(TestIds.MemberPicked)).ToContainTextAsync("Adding Ana Torres (ana.torres@contoso.example)");
        await Expect(search).ToHaveAttributeAsync("aria-expanded", "false");
        await FooterButton(dialog, "Add member").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        var member = billing.GetByTestId(TestIds.ProjectMember);
        await Expect(member).ToHaveCountAsync(1);
        await Expect(member).ToContainTextAsync("Ana Torres");
        await Expect(member).ToContainTextAsync("ana.torres@contoso.example");
        await Expect(member.Locator(".row-text")).ToHaveAttributeAsync("title", $"Object ID {DirectoryPeople.AnaTorres.ObjectId:D}");
        var stored = Assert.ContainsSingle(Inventory.Projects.Members.Where(m => m.MemberObjectId == DirectoryPeople.AnaTorres.ObjectId));
        Assert.AreEqual("Ana Torres|ana.torres@contoso.example", $"{stored.DisplayName}|{stored.Email}");
        Assert.AreEqual("project.member_added", Inventory.Audit[^1].Action);
        Assert.DoesNotContain("Ana", Inventory.Audit[^1].ChangeJson ?? string.Empty, "The ledger keeps no name.");
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task WhenTheDirectoryCannotBeSearchedTheDialogSaysSoAndAPastedObjectIdStillAddsTheMember(int width)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        Host.People.Unavailable = true;
        var billing = ProjectCard(page, "billing");
        await ChooseProjectActionAsync(page, billing, "Add member");
        var dialog = ProjectsDialog(page);
        var pasted = Guid.Parse("30000000-0000-0000-0000-000000000009");

        await dialog.GetByTestId(TestIds.MemberSearch).FillAsync("ana");

        await Expect(dialog.GetByTestId(TestIds.MemberSearchUnavailable)).ToContainTextAsync("Directory search is unavailable");
        await Expect(dialog.GetByTestId(TestIds.MemberOptions)).ToHaveCountAsync(0);
        var input = dialog.GetByTestId(TestIds.MemberPaste).Locator("input");
        await input.FillAsync(pasted.ToString("D"));
        await input.BlurAsync();
        await FooterButton(dialog, "Add member").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(billing.GetByTestId(TestIds.ProjectMember)).ToContainTextAsync(pasted.ToString("D"));
        var stored = Assert.ContainsSingle(Inventory.Projects.Members.Where(m => m.MemberObjectId == pasted));
        Assert.IsNull(stored.DisplayName);
    }

    [TestMethod]
    public async Task SavingWithNobodyPickedOrPastedSaysWhatIsMissingAndAddsNobody()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add member");
        var dialog = ProjectsDialog(page);
        var members = Inventory.Projects.Members.Count;

        await FooterButton(dialog, "Add member").ClickAsync();

        await Expect(dialog).ToContainTextAsync(ProjectsViewModelMapper.PersonRequired);
        await Expect(dialog.GetByTestId(TestIds.MemberSearch)).ToHaveAttributeAsync("aria-invalid", "true");
        Assert.HasCount(members, Inventory.Projects.Members);
    }

    private static ILocator FooterButton(ILocator dialog, string text) =>
        dialog.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex($@"^\s*{Regex.Escape(text)}\s*$") });
}
