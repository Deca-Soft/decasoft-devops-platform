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
}
