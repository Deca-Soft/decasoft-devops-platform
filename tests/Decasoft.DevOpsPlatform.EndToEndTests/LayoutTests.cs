using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class LayoutTests : BrowserTest
{
    [TestMethod]
    [DataRow(Screen.InventoryAdmin)]
    [DataRow(Screen.InventoryViewer)]
    [DataRow(Screen.AccessDenied)]
    public async Task AtPhoneWidthTheUserNameAndSignOutAreOnTheFirstScreenAndUncovered(Screen screen)
    {
        var page = await OpenScreenAsync(screen, PhoneWidth);
        if (ScreenChecks.HasProfileMenu(screen))
        {
            await OpenProfileMenuAsync(page);
        }

        var problems = await ScreenChecks.LayoutProblemsAsync(page, [TestIds.LayoutUserName, TestIds.SignOut]);

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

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
    [DataRow(Screen.MyRequests, DesktopWidth)]
    [DataRow(Screen.MyRequests, PhoneWidth)]
    [DataRow(Screen.NewRequest, DesktopWidth)]
    [DataRow(Screen.NewRequest, PhoneWidth)]
    [DataRow(Screen.RequestRequester, DesktopWidth)]
    [DataRow(Screen.RequestRequester, PhoneWidth)]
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
    public async Task EachScreenFitsItsWidthWithItsKeyElementsVisibleAndApart(Screen screen, int width)
    {
        var page = await OpenScreenAsync(screen, width);

        var problems = await ScreenChecks.LayoutProblemsAsync(page, ScreenChecks.KeyElements(screen, width));

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task TheInventoryTitleAndItsBadgeShareOneCentredLine(int width)
    {
        var page = await OpenScreenAsync(Screen.InventoryNotConfigured, width);

        var problems = await ScreenChecks.TitleLineProblemsAsync(page);

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task TheFilterButtonsAreAsTallAsTheInputsAndEndOnTheirLine(int width)
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, width);

        var problems = await ScreenChecks.FilterLineProblemsAsync(page, buttonsBesideInputs: width >= ShellBreakpoint);

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public async Task TheFilterCheckFindsInputsLiftedAboveTheButtons()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        // The library's own field margin, which puts Apply below the inputs.
        await page.AddStyleTagAsync(new() { Content = $"[data-testid=\"{TestIds.InventoryFilters}\"] fluent-field {{ margin-bottom: 12px !important; }}" });

        var problems = await ScreenChecks.FilterLineProblemsAsync(page, buttonsBesideInputs: true);

        Assert.IsTrue(problems.Any(problem => problem.StartsWith("Apply ends at", StringComparison.Ordinal)), string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public async Task TheTitleLineCheckFindsABadgeOffTheTitlesMiddle()
    {
        var page = await OpenScreenAsync(Screen.InventoryNotConfigured, DesktopWidth);
        await page.AddStyleTagAsync(new() { Content = $"[data-testid=\"{TestIds.InventoryNotConfigured}\"] {{ align-self: flex-end; }}" });

        var problems = await ScreenChecks.TitleLineProblemsAsync(page);

        Assert.IsTrue(problems.Any(problem => problem.StartsWith("The badge's middle is", StringComparison.Ordinal)), string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public async Task TheLayoutCheckFindsAHiddenSignOutAndACoveredUserName()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, PhoneWidth);
        await OpenProfileMenuAsync(page);
        await page.AddStyleTagAsync(new() { Content = $"[data-testid=\"{TestIds.SignOut}\"] {{ visibility: hidden; }}" });
        await page.EvaluateAsync("""
            () => {
                const cover = document.createElement('div');
                cover.style.cssText = 'position: fixed; top: 0; left: 0; right: 0; height: 120px; background: #fff; z-index: 1000;';
                document.body.append(cover);
            }
            """);

        var problems = await ScreenChecks.LayoutProblemsAsync(page, [TestIds.LayoutUserName, TestIds.SignOut]);

        Assert.Contains($"{TestIds.SignOut} is not visible.", problems);
        Assert.Contains($"{TestIds.LayoutUserName} is outside the first screen or covered by another element.", problems);
    }
}
