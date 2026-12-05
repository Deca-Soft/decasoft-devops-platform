using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
public sealed class VisualTests : BrowserTest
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
    public async Task EachScreenMatchesItsApprovedImage(Screen screen, int width)
    {
        var page = await OpenScreenAsync(screen, width);

        var problems = await ScreenChecks.VisualProblemsAsync(page, ScreenName(screen, width), ArtifactsDirectory);

        AttachScreenshot(ScreenName(screen, width));
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public async Task TheVisualCheckFindsAMovedButton()
    {
        var name = ScreenName(Screen.InventoryViewer, DesktopWidth);
        Assert.IsTrue(File.Exists(Path.Combine(EndToEnd.BaselineDirectory, name + ".png")), "This check needs the approved image of " + name);
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        await page.AddStyleTagAsync(new() { Content = $"[data-testid=\"{TestIds.SignOut}\"] {{ margin-left: 48px; }}" });

        var problems = await ScreenChecks.VisualProblemsAsync(page, name, ArtifactsDirectory, mayApprove: false);

        Assert.HasCount(1, problems);
        Assert.Contains("differs from the approved image", problems[0]);
    }

    private void AttachScreenshot(string name)
    {
        foreach (var file in Directory.EnumerateFiles(ArtifactsDirectory, name + "*.png"))
        {
            TestContext.AddResultFile(file);
        }
    }
}
