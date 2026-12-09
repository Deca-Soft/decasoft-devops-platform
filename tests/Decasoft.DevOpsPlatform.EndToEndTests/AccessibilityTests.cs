using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class AccessibilityTests : BrowserTest
{
    [TestMethod]
    [DataRow(Screen.InventoryAdmin, DesktopWidth)]
    [DataRow(Screen.InventoryAdmin, PhoneWidth)]
    [DataRow(Screen.InventoryViewer, DesktopWidth)]
    [DataRow(Screen.InventoryViewer, PhoneWidth)]
    [DataRow(Screen.AccessDenied, DesktopWidth)]
    [DataRow(Screen.AccessDenied, PhoneWidth)]
    [DataRow(Screen.SignedOut, DesktopWidth)]
    [DataRow(Screen.SignedOut, PhoneWidth)]
    [DataRow(Screen.InventoryScopeAdmin, DesktopWidth)]
    [DataRow(Screen.InventoryScopeAdmin, PhoneWidth)]
    [DataRow(Screen.InventoryEmpty, DesktopWidth)]
    [DataRow(Screen.InventoryEmpty, PhoneWidth)]
    [DataRow(Screen.Projects, DesktopWidth)]
    [DataRow(Screen.Projects, PhoneWidth)]
    [DataRow(Screen.Settings, DesktopWidth)]
    [DataRow(Screen.Settings, PhoneWidth)]
    [DataRow(Screen.ProjectsDialog, DesktopWidth)]
    [DataRow(Screen.ProjectsDialog, PhoneWidth)]
    [DataRow(Screen.ProjectsMemberSearch, DesktopWidth)]
    [DataRow(Screen.ProjectsMemberSearch, PhoneWidth)]
    [DataRow(Screen.ProjectsScopePicker, DesktopWidth)]
    [DataRow(Screen.ProjectsScopePicker, PhoneWidth)]
    [DataRow(Screen.InventoryNotConfigured, DesktopWidth)]
    [DataRow(Screen.InventoryNotConfigured, PhoneWidth)]
    [DataRow(Screen.MyRequests, DesktopWidth)]
    [DataRow(Screen.MyRequests, PhoneWidth)]
    [DataRow(Screen.NewRequest, DesktopWidth)]
    [DataRow(Screen.NewRequest, PhoneWidth)]
    [DataRow(Screen.RequestRequester, DesktopWidth)]
    [DataRow(Screen.RequestRequester, PhoneWidth)]
    [DataRow(Screen.RequestApproved, DesktopWidth)]
    [DataRow(Screen.RequestApproved, PhoneWidth)]
    [DataRow(Screen.Approvals, DesktopWidth)]
    [DataRow(Screen.Approvals, PhoneWidth)]
    [DataRow(Screen.ApprovalsReadyToRun, DesktopWidth)]
    [DataRow(Screen.ApprovalsReadyToRun, PhoneWidth)]
    [DataRow(Screen.Notifications, DesktopWidth)]
    [DataRow(Screen.Notifications, PhoneWidth)]
    [DataRow(Screen.HomeApprover, DesktopWidth)]
    [DataRow(Screen.HomeApprover, PhoneWidth)]
    [DataRow(Screen.HomeRequester, DesktopWidth)]
    [DataRow(Screen.HomeRequester, PhoneWidth)]
    [DataRow(Screen.HomeViewer, DesktopWidth)]
    [DataRow(Screen.HomeViewer, PhoneWidth)]
    [DataRow(Screen.Execution, DesktopWidth)]
    [DataRow(Screen.Execution, PhoneWidth)]
    public async Task EachScreenHasNoWcag21AaViolations(Screen screen, int width)
    {
        var page = await OpenScreenAsync(screen, width);

        var problems = await ScreenChecks.AccessibilityProblemsAsync(page);

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    [DataRow(ShellState.ProfileMenuOpen, DesktopWidth)]
    [DataRow(ShellState.ProfileMenuOpen, PhoneWidth)]
    [DataRow(ShellState.DrawerOpen, PhoneWidth)]
    [DataRow(ShellState.DarkDs, DesktopWidth)]
    [DataRow(ShellState.DarkDs, PhoneWidth)]
    public async Task EachShellStateHasNoWcag21AaViolations(ShellState state, int width)
    {
        var page = await OpenScreenAsync(Screen.InventoryAdmin, width);
        switch (state)
        {
            case ShellState.ProfileMenuOpen:
                await OpenProfileMenuAsync(page);
                break;
            case ShellState.DrawerOpen:
                await page.GetByTestId(TestIds.LayoutMenuButton).GetByRole(AriaRole.Button).ClickAsync();
                await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Inventory", Exact = true }).Locator("visible=true")).ToHaveCountAsync(1);
                break;
            case ShellState.DarkDs:
                await page.EvaluateAsync("() => localStorage.setItem('devopsapp:theme', 'dark-ds')");
                await page.ReloadAsync();
                await WaitForInventoryRowsAsync(page);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, null);
        }

        var problems = await ScreenChecks.AccessibilityProblemsAsync(page);

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public async Task TheAccessibilityCheckFindsAFieldWithoutALabel()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        await page.EvaluateAsync("() => document.querySelector('main').append(document.createElement('input'))");

        var problems = await ScreenChecks.AccessibilityProblemsAsync(page);

        Assert.IsTrue(problems.Any(problem => problem.StartsWith("label ", StringComparison.Ordinal)), string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public async Task ThePageBehindAnOpenDialogIsVisibleAgainAfterTheAccessibilityCheck()
    {
        var page = await OpenScreenAsync(Screen.ProjectsDialog, DesktopWidth);
        var visible = await page.EvaluateAsync<int>(VisibleElementsScript);
        var styled = await page.Locator("[style*='opacity']").CountAsync();

        await ScreenChecks.AccessibilityProblemsAsync(page);

        Assert.AreEqual(visible, await page.EvaluateAsync<int>(VisibleElementsScript));
        Assert.AreEqual(styled, await page.Locator("[style*='opacity']").CountAsync());
        await Expect(ProjectCard(page, "billing")).ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task TheAccessibilityCheckStillJudgesWhatIsInsideAnOpenDialog()
    {
        var page = await OpenScreenAsync(Screen.ProjectsDialog, DesktopWidth);
        await page.GetByTestId(TestIds.ProjectsDialog).EvaluateAsync("""
            form => {
                const text = document.createElement('p');
                text.textContent = 'Grey on grey inside the dialog';
                text.style.cssText = 'color: #777; background: #888;';
                form.append(text);
            }
            """);

        var problems = await ScreenChecks.AccessibilityProblemsAsync(page);

        Assert.IsTrue(problems.Any(problem => problem.StartsWith("color-contrast ", StringComparison.Ordinal)), string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public async Task TheAccessibilityCheckFailsOnAContrastAxeCannotDecide()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        await page.EvaluateAsync("""
            () => {
                const text = document.createElement('p');
                text.textContent = 'Text over a gradient';
                text.style.cssText = 'color: #777; background-image: linear-gradient(#fff, #000);';
                document.querySelector('main').append(text);
            }
            """);

        var problems = await ScreenChecks.AccessibilityProblemsAsync(page);

        Assert.IsTrue(problems.Any(problem => problem.StartsWith("color-contrast ", StringComparison.Ordinal)), string.Join(Environment.NewLine, problems));
    }

    private const string VisibleElementsScript =
        "() => [...document.querySelectorAll('*')].filter(e => e.checkVisibility({ opacityProperty: true, visibilityProperty: true })).length";
}
