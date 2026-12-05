namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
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
    public async Task EachScreenHasNoWcag21AaViolations(Screen screen, int width)
    {
        var page = await OpenScreenAsync(screen, width);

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
}
