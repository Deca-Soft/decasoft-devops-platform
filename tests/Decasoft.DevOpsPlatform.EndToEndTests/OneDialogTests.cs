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

    [TestMethod]
    public async Task ADoubleClickOnNewProjectOpensOneDialogAndTheButtonOpensItAgainOnceItCloses()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        var newProject = page.GetByTestId(TestIds.ProjectsNew);
        var dialogs = ProjectsDialog(page);

        await newProject.DblClickAsync();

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

        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Enter");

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

        await addEnvironment.DblClickAsync();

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

    private static ILocator FooterButton(ILocator dialog, string text) =>
        dialog.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex($@"^\s*{Regex.Escape(text)}\s*$") });
}
