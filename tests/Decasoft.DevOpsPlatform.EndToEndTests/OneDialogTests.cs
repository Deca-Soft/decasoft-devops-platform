using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class OneDialogTests : BrowserTest
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    // Fired in one script, so both reach the server before it can answer the first, however fast it is.
    private const string TwoClicks = "button => { button.click(); button.click(); }";

    private const string TwoEnters =
        "button => { for (let i = 0; i < 2; i++) for (const type of ['keydown', 'keypress', 'keyup']) " +
        "button.dispatchEvent(new KeyboardEvent(type, { key: 'Enter', code: 'Enter', bubbles: true, composed: true, cancelable: true })); }";

    [TestMethod]
    public async Task ADoubleClickOnNewProjectOpensOneDialogAndTheButtonOpensItAgainOnceItCloses()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        var newProject = page.GetByTestId(TestIds.ProjectsNew);
        var dialogs = ProjectsDialog(page);

        await newProject.EvaluateAsync(TwoClicks);

        await Expect(dialogs.First.GetByTestId(TestIds.ProjectsDialog)).ToBeVisibleAsync();
        await AssertStaysAbsentAsync(dialogs.Nth(1), Settle);
        await FooterButton(dialogs, "Cancel").ClickAsync();
        await Expect(dialogs).ToHaveCountAsync(0);
        await newProject.ClickAsync();
        await Expect(dialogs.GetByTestId(TestIds.ProjectsDialog)).ToBeVisibleAsync();
        await AssertStaysAbsentAsync(dialogs.Nth(1), Settle);
    }

    [TestMethod]
    public async Task EnterPressedTwiceOnNewProjectOpensOneDialogAndEnterOpensItAgainOnceItCloses()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        var newProject = page.GetByTestId(TestIds.ProjectsNew);
        var dialogs = ProjectsDialog(page);
        await newProject.FocusAsync();

        await newProject.EvaluateAsync(TwoEnters);

        await Expect(dialogs.First.GetByTestId(TestIds.ProjectsDialog)).ToBeVisibleAsync();
        await AssertStaysAbsentAsync(dialogs.Nth(1), Settle);
        await page.Keyboard.PressAsync("Escape");
        await Expect(dialogs).ToHaveCountAsync(0);
        await Expect(newProject).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(dialogs.GetByTestId(TestIds.ProjectsDialog)).ToBeVisibleAsync();
        await AssertStaysAbsentAsync(dialogs.Nth(1), Settle);
    }

    [TestMethod]
    public async Task ADoubleClickOnAddEnvironmentOpensOneDialogThatReadsTheListsOnce()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        var addEnvironment = ProjectCard(page, "billing").GetByTestId(TestIds.ProjectAddEnvironment);
        var dialogs = ProjectsDialog(page);

        await addEnvironment.EvaluateAsync(TwoClicks);

        await WaitForScopeListsAsync(dialogs.First);
        await AssertStaysAbsentAsync(dialogs.Nth(1), Settle);
        Assert.AreEqual(1, Host.Scopes.Reads, "One dialog reads the lists once.");
        await FooterButton(dialogs, "Cancel").ClickAsync();
        await Expect(dialogs).ToHaveCountAsync(0);
        await addEnvironment.ClickAsync();
        await WaitForScopeListsAsync(dialogs);
        await AssertStaysAbsentAsync(dialogs.Nth(1), Settle);
        Assert.AreEqual(2, Host.Scopes.Reads, "Opened again, the dialog reads the lists again, once.");
    }

    [TestMethod]
    public async Task ADoubleClickOnAddMemberOpensOneDialogAndTheButtonOpensItAgainOnceItCloses()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        var addMember = ProjectCard(page, "billing").GetByTestId(TestIds.ProjectAddMember);
        var dialogs = ProjectsDialog(page);

        await addMember.EvaluateAsync(TwoClicks);

        await Expect(dialogs.First.GetByTestId(TestIds.MemberSearch)).ToBeVisibleAsync();
        await AssertStaysAbsentAsync(dialogs.Nth(1), Settle);
        await FooterButton(dialogs, "Cancel").ClickAsync();
        await Expect(dialogs).ToHaveCountAsync(0);
        await addMember.ClickAsync();
        await Expect(dialogs.GetByTestId(TestIds.MemberSearch)).ToBeVisibleAsync();
        await AssertStaysAbsentAsync(dialogs.Nth(1), Settle);
    }

    [TestMethod]
    public async Task ADoubleClickOnAnOverflowMenuItemOpensOneDialogAndTheItemOpensItAgainOnceItCloses()
    {
        var page = await OpenScreenAsync(Screen.Projects, PhoneWidth);
        var billing = ProjectCard(page, "billing");
        var dialogs = ProjectsDialog(page);
        await billing.GetByTestId(TestIds.ProjectActions).First.ClickAsync();
        var rename = page.Locator(".overflow-panel:popover-open").GetByRole(AriaRole.Button, new() { Name = "Rename", Exact = true });

        await rename.EvaluateAsync(TwoClicks);

        await Expect(dialogs.First.GetByTestId(TestIds.ProjectsDialog)).ToBeVisibleAsync();
        await AssertStaysAbsentAsync(dialogs.Nth(1), Settle);
        await FooterButton(dialogs, "Cancel").ClickAsync();
        await Expect(dialogs).ToHaveCountAsync(0);
        await ChooseProjectActionAsync(page, billing, "Rename");
        await Expect(dialogs.GetByTestId(TestIds.ProjectsDialog)).ToBeVisibleAsync();
        await AssertStaysAbsentAsync(dialogs.Nth(1), Settle);
    }

    private static ILocator FooterButton(ILocator dialog, string text) =>
        dialog.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex($@"^\s*{Regex.Escape(text)}\s*$") });
}
