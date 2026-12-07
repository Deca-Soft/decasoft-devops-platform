using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class ConfirmationKeyTests : BrowserTest
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    [TestMethod]
    [DataRow("member")]
    [DataRow("environment")]
    [DataRow("project")]
    public async Task EnterPressedAgainOnceARemovalDialogShowsLeavesItOpenAndRemovesNothing(string item)
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        var (trigger, listed) = await RemovalAsync(page, item);
        var dialog = ProjectsDialog(page);
        var counts = Counts();
        await trigger.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(dialog.GetByTestId(TestIds.ProjectsDialog)).ToBeVisibleAsync();

        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.DownAsync("Enter");
        await page.Keyboard.DownAsync("Enter");
        await page.Keyboard.UpAsync("Enter");

        await AssertStaysOpenAsync(dialog);
        await Expect(listed).ToHaveCountAsync(1);
        Assert.AreEqual(counts, Counts());
    }

    [TestMethod]
    [DataRow("Enter")]
    [DataRow(" ")]
    public async Task ARemovalIsConfirmedByTabbingToItsButtonAndPressingIt(string key)
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        var (trigger, listed) = await RemovalAsync(page, "member");
        var dialog = ProjectsDialog(page);
        var members = Inventory.Projects.Members.Count;
        await trigger.ClickAsync();
        await Expect(dialog.GetByTestId(TestIds.ProjectsDialog)).ToBeVisibleAsync();
        var confirm = FooterButton(dialog, "Remove member");
        for (var tabs = 0; tabs < 10 && !await confirm.EvaluateAsync<bool>("button => button.matches(':focus')"); tabs++)
        {
            await page.Keyboard.PressAsync("Tab");
        }

        await Expect(confirm).ToBeFocusedAsync();
        await page.Keyboard.PressAsync(key);

        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(listed).ToHaveCountAsync(0);
        Assert.HasCount(members - 1, Inventory.Projects.Members);
        Assert.AreEqual("project.member_removed", Inventory.Audit[^1].Action);
    }

    private async Task<(ILocator Trigger, ILocator Listed)> RemovalAsync(IPage page, string item)
    {
        switch (item)
        {
            case "member":
                var member = ProjectCard(page, "platform").GetByTestId(TestIds.ProjectMember).Filter(new() { HasText = ViewerObjectId.ToString("D") });
                return (member.Locator("fluent-button").Filter(new() { HasText = "Remove" }), member);
            case "environment":
                var environment = ProjectCard(page, "billing").GetByTestId(TestIds.ProjectEnvironment).Filter(new() { HasText = "rg-billing · subscription" });
                return (environment.Locator("fluent-button").Filter(new() { HasText = "Remove" }), environment);
            default:
                Inventory.WithProject("empty", []);
                await page.Locator(".command-bar fluent-button").Filter(new() { HasText = "Refresh" }).ClickAsync();
                var project = ProjectCard(page, "empty");
                await Expect(project).ToHaveCountAsync(1);
                return (project.Locator(".project-head fluent-button").Filter(new() { HasText = "Delete project" }), project);
        }
    }

    private (int Projects, int Environments, int Members) Counts() =>
        (Inventory.Projects.Projects.Count, Inventory.Projects.Environments.Count, Inventory.Projects.Members.Count);

    // Present at any instant proves nothing about a removal on its way, so the dialog is watched for a while.
    private static async Task AssertStaysOpenAsync(ILocator dialog)
    {
        try
        {
            await dialog.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = (float)Settle.TotalMilliseconds });
        }
        catch (TimeoutException)
        {
            return;
        }

        Assert.Fail($"{dialog} closed within {Settle.TotalSeconds} s.");
    }

    private static ILocator FooterButton(ILocator dialog, string text) =>
        dialog.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex($@"^\s*{Regex.Escape(text)}\s*$") });
}
