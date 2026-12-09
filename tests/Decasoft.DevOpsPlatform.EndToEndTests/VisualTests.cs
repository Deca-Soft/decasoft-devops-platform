using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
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
    [DataRow(Screen.InventoryScopeAdmin, DesktopWidth)]
    [DataRow(Screen.InventoryScopeAdmin, PhoneWidth)]
    [DataRow(Screen.InventoryScopeApprover, DesktopWidth)]
    [DataRow(Screen.InventoryScopeApprover, PhoneWidth)]
    [DataRow(Screen.InventoryScopeRequester, DesktopWidth)]
    [DataRow(Screen.InventoryScopeRequester, PhoneWidth)]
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
    [DataRow(Screen.RequestVerified, DesktopWidth)]
    [DataRow(Screen.RequestVerified, PhoneWidth)]
    [DataRow(Screen.RequestFailed, DesktopWidth)]
    [DataRow(Screen.RequestFailed, PhoneWidth)]
    [DataRow(Screen.RequestPreviewFailed, DesktopWidth)]
    [DataRow(Screen.RequestPreviewFailed, PhoneWidth)]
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
    public async Task EachScreenMatchesItsApprovedImage(Screen screen, int width)
    {
        var name = ScreenName(screen, width);
        if (EndToEnd.ApproveFrom is { } candidates)
        {
            // An approval run compares nothing; failing, not skipping, keeps a variable left set from ending in a green exit code.
            var (candidate, approved) = ScreenChecks.Approve(name, candidates);
            Assert.Fail($"Approved {candidate} as {approved}; nothing was compared. Check the change in git, unset {EndToEnd.ApproveFromVariable} and run again to compare.");
        }

        var page = await OpenScreenAsync(screen, width);

        var problems = await ScreenChecks.VisualProblemsAsync(page, name, ScreensDirectory);

        AttachScreenshots(name);
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public async Task TheVisualCheckFindsAMovedButton()
    {
        var name = ScreenName(Screen.InventoryViewer, DesktopWidth);
        Assert.IsTrue(File.Exists(Path.Combine(EndToEnd.BaselineDirectory, name + ".png")), "This check needs the approved image of " + name);
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        await page.AddStyleTagAsync(new() { Content = $"[data-testid=\"{TestIds.ProfileMenu}\"] {{ translate: -48px 0; }}" });

        var problems = await ScreenChecks.VisualProblemsAsync(page, name, ArtifactsDirectory);

        Assert.HasCount(1, problems);
        Assert.Contains("differs from the approved image", problems[0]);
    }

    private void AttachScreenshots(string name)
    {
        foreach (var file in Directory.EnumerateFiles(ScreensDirectory, name + ".*png"))
        {
            TestContext.AddResultFile(file);
        }
    }
}
