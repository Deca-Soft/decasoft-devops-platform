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
    public async Task TheDialogStaysPutWhilePeopleAreListedAndPicked(int width)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add member");
        var dialog = ProjectsDialog(page);
        var search = dialog.GetByTestId(TestIds.MemberSearch);
        var options = dialog.GetByTestId(TestIds.MemberOptions).GetByRole(AriaRole.Option);
        await Expect(search).ToBeFocusedAsync();
        var opened = await DialogTopAsync(dialog);

        await search.FillAsync("ana");
        await Expect(options).ToHaveCountAsync(2);
        var listed = await DialogTopAsync(dialog);
        await options.Last.ClickAsync();
        await Expect(dialog.GetByTestId(TestIds.MemberPicked)).ToBeVisibleAsync();
        var picked = await DialogTopAsync(dialog);

        Assert.AreEqual(opened, listed, 0.5, "The dialog moved when people were listed.");
        Assert.AreEqual(listed, picked, 0.5, "The dialog moved when a person was picked.");
    }

    [TestMethod]
    [DataRow(DesktopWidth, false)]
    [DataRow(DesktopWidth, true)]
    [DataRow(PhoneWidth, false)]
    [DataRow(PhoneWidth, true)]
    public async Task ThePasteFieldStaysPutWhileASearchRunsAndAnswers(int width, bool unavailable)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add member");
        var dialog = ProjectsDialog(page);
        var search = dialog.GetByTestId(TestIds.MemberSearch);
        var status = dialog.GetByTestId(TestIds.MemberSearchStatus);
        var paste = dialog.GetByTestId(TestIds.MemberPaste);
        await Expect(search).ToBeFocusedAsync();
        var opened = await TopAsync(paste);
        Host.People.Unavailable = unavailable;
        Host.People.HoldAnswers();

        await search.FillAsync("zzz");
        await Expect(status).ToHaveTextAsync("Searching…");
        var searching = await TopAsync(paste);
        Host.People.ReleaseAnswers();
        await Expect(unavailable ? dialog.GetByTestId(TestIds.MemberSearchUnavailable) : status.Filter(new() { HasText = "No one" })).ToBeVisibleAsync();
        var answered = await TopAsync(paste);

        Assert.AreEqual(opened, searching, 0.5, "The paste field moved when the search started.");
        Assert.AreEqual(searching, answered, 0.5, "The paste field moved when the search answered.");
    }

    [TestMethod]
    public async Task ArrowingToTheLastOfTenPeopleBringsThemIntoViewInAShortWindow()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        await page.SetViewportSizeAsync(DesktopWidth, ShortHeight);
        Host.People.Crowded = true;
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add member");
        var dialog = ProjectsDialog(page);
        var search = dialog.GetByTestId(TestIds.MemberSearch);
        var options = dialog.GetByTestId(TestIds.MemberOptions).GetByRole(AriaRole.Option);
        await search.FillAsync("ana");
        await Expect(options).ToHaveCountAsync(10);

        for (var i = 0; i < 10; i++)
        {
            await search.PressAsync("ArrowDown");
        }

        await Expect(options.Last).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(options.Last).ToBeInViewportAsync(new() { Ratio = 1 });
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

    [TestMethod]
    public async Task EscapeClosesTheListFirstAndTheDialogSecond()
    {
        var page = await OpenScreenAsync(Screen.ProjectsMemberSearch, DesktopWidth);
        var dialog = ProjectsDialog(page);
        var search = dialog.GetByTestId(TestIds.MemberSearch);

        await search.PressAsync("Escape");

        await Expect(search).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(dialog.GetByTestId(TestIds.MemberOptions)).ToHaveCountAsync(0);
        await Expect(search).ToBeVisibleAsync();
        await search.PressAsync("Escape");
        await Expect(dialog).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task TypingAnotherTermTakesTheOldListAwayAndEnterPicksNobodyFromTheNewOne()
    {
        var page = await OpenScreenAsync(Screen.ProjectsMemberSearch, DesktopWidth);
        var dialog = ProjectsDialog(page);
        var search = dialog.GetByTestId(TestIds.MemberSearch);
        var options = dialog.GetByTestId(TestIds.MemberOptions).GetByRole(AriaRole.Option);
        await search.PressAsync("ArrowDown");
        await Expect(options.First).ToHaveAttributeAsync("aria-selected", "true");
        Host.People.HoldAnswers();

        await search.FillAsync("bru");
        await Expect(options).ToHaveCountAsync(0);
        await search.PressAsync("Enter");
        Host.People.ReleaseAnswers();
        await Expect(options).ToHaveCountAsync(1);
        await Expect(options.First).ToContainTextAsync("Bruno Díaz");
        await search.PressAsync("Enter");

        await Expect(options.First).ToHaveAttributeAsync("aria-selected", "false");
        await AssertStaysAbsentAsync(dialog.GetByTestId(TestIds.MemberPicked), TimeSpan.FromSeconds(1));
    }

    [TestMethod]
    public async Task AnAnswerArrivingAfterThePageWentAwayLeavesTheCircuitWorking()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add member");
        var dialog = ProjectsDialog(page);
        Host.People.HoldAnswers();

        await dialog.GetByTestId(TestIds.MemberSearch).FillAsync("ana");
        await WaitUntilAsync(() => !Host.People.Terms.IsEmpty);
        await page.EvaluateAsync("() => Blazor.navigateTo('/inventory')");
        await Expect(page.GetByTestId(TestIds.InventoryTitle)).ToBeVisibleAsync();
        var answered = Host.People.Answered;
        Host.People.ReleaseAnswers();
        await WaitUntilAsync(() => Host.People.Answered > answered);
        await Task.Delay(TimeSpan.FromSeconds(1));

        await Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
        await page.EvaluateAsync("() => Blazor.navigateTo('/projects')");
        await Expect(page.GetByTestId(TestIds.ProjectCard)).ToHaveCountAsync(2);
        await Expect(page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
    }

    // A guard on DOP-78's rendered value, which never follows the typing: it passed before DOP-181 too.
    [TestMethod]
    public async Task GuardTheSearchKeepsEveryCharacterTypedWhileRendersArriveLate()
    {
        const string typed = "anahi.ruiz@contoso";
        var (page, circuit) = await OpenProjectsOverASlowCircuitAsync();
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add member");
        var dialog = ProjectsDialog(page);
        var search = dialog.GetByTestId(TestIds.MemberSearch);
        await Expect(search).ToBeFocusedAsync();

        await search.PressSequentiallyAsync(typed, new() { Delay = KeyGapMilliseconds });

        await Expect(search).ToHaveValueAsync(typed);
        var options = dialog.GetByTestId(TestIds.MemberOptions).GetByRole(AriaRole.Option);
        await Expect(options).ToHaveCountAsync(1);
        await Expect(options).ToContainTextAsync("Anahí Ruiz");
        Assert.AreEqual(1, circuit.Connections, "The circuit's socket went through the delaying route.");
        Assert.IsGreaterThan(0, circuit.DelayedFrames, "The server's frames were held.");
    }

    [TestMethod]
    public async Task ABackspaceSentBeforeAPersonsPickArrivesLeavesTheSearchShowingWhatWasTyped()
    {
        const string typed = "anahi.ruiz@contoso";
        var (page, circuit) = await OpenProjectsOverASlowCircuitAsync();
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add member");
        var dialog = ProjectsDialog(page);
        var search = dialog.GetByTestId(TestIds.MemberSearch);
        var options = dialog.GetByTestId(TestIds.MemberOptions).GetByRole(AriaRole.Option);
        await Expect(search).ToBeFocusedAsync();
        await search.PressSequentiallyAsync(typed);
        await Expect(options).ToHaveCountAsync(1);
        await search.PressAsync("ArrowDown");
        await Expect(options.First).ToHaveAttributeAsync("aria-selected", "true");
        await circuit.SettleAsync();
        circuit.Hold();
        var settled = circuit.RenderBatchesSent;

        await page.Keyboard.PressAsync("Enter");
        var picked = await circuit.RendersAfterAsync(settled);
        await page.Keyboard.PressAsync("Backspace");
        await circuit.RendersAfterAsync(picked);
        circuit.ReleaseAll();
        await circuit.SettleAsync();

        await Expect(dialog.GetByTestId(TestIds.MemberPicked)).ToHaveCountAsync(0);
        await Expect(search).ToHaveValueAsync(typed[..^1]);
    }

    [TestMethod]
    public async Task PickingTheSamePersonAgainAfterEditingTheSearchShowsTheirNameAgain()
    {
        var page = await OpenScreenAsync(Screen.ProjectsMemberSearch, DesktopWidth);
        var dialog = ProjectsDialog(page);
        var search = dialog.GetByTestId(TestIds.MemberSearch);
        var anahi = dialog.GetByTestId(TestIds.MemberOptions).GetByRole(AriaRole.Option).Filter(new() { HasText = "Anahí Ruiz" });
        var picked = dialog.GetByTestId(TestIds.MemberPicked);
        await anahi.ClickAsync();
        await Expect(search).ToHaveValueAsync("Anahí Ruiz");
        await search.FillAsync("anah");
        await Expect(picked).ToHaveCountAsync(0);

        await anahi.ClickAsync();

        await Expect(picked).ToContainTextAsync("Anahí Ruiz");
        await Expect(search).ToHaveValueAsync("Anahí Ruiz");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.IsLessThan(until, DateTime.UtcNow, "Waited 10 s.");
            await Task.Delay(50);
        }
    }

    private static ILocator FooterButton(ILocator dialog, string text) =>
        dialog.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex($@"^\s*{Regex.Escape(text)}\s*$") });
}
