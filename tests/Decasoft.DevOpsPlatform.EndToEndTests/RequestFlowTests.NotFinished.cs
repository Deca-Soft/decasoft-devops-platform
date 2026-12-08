using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Web.UI;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

// A preview cut off by a stopped host and then expired (DOP-139): a warning the requester can act on, never an error.
public sealed partial class RequestFlowTests
{
    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task ARequestWhosePreviewDidNotFinishShowsAWarningAndPreviewAgainAndNoError(int width)
    {
        var page = await OpenAsync(width);
        var dev = AddDevEnvironment();
        var requester = await UserIdOfAsync(RequesterObjectId);
        // The job took the preview and its host stopped; the run expired since.
        var request = Seeds.Previewing(Platform, dev, requester, "stnotfinished01", Clock.GetUtcNow() - PreviewRun.Timeout - TimeSpan.FromMinutes(1));
        await SignInAsync(page, "requester");

        await GoToAsync(page, $"/requests/{request.Id}");

        await Expect(page.GetByTestId(TestIds.RequestPreviewNotFinished)).ToContainTextAsync("The preview of v1 was stopped before it finished, so nothing was checked.");
        await Expect(page.GetByTestId(TestIds.RequestPreviewAgain)).ToBeVisibleAsync();
        await Expect(page.GetByTestId(TestIds.RequestPreviewFailed)).ToHaveCountAsync(0);
        await Expect(page.GetByTestId(TestIds.RequestError)).ToHaveCountAsync(0);
        var problems = await ScreenChecks.AccessibilityProblemsAsync(page);
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }
}
