using System.Text.Json;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class ThemeTests : BrowserTest
{
    // colorNeutralBackground1 in each theme: Fluent's webDarkTheme and webLightTheme, and the Dark DS block of theme.css.
    private const string DarkSurface = "#292929";
    private const string LightSurface = "#ffffff";
    private const string DarkDsSurface = "#211f1c";

    // Records the theme of every frame from the first one on, before any of the page's own scripts run.
    private const string RecordFramesScript = """
        window.__themeFrames = [];
        const record = () => {
            const html = document.documentElement;
            window.__themeFrames.push({
                theme: html.getAttribute('data-app-theme'),
                surface: getComputedStyle(html).getPropertyValue('--colorNeutralBackground1').trim().toLowerCase(),
            });
            if (window.__themeFrames.length < 300) {
                requestAnimationFrame(record);
            }
        };
        requestAnimationFrame(record);
        """;

    [TestMethod]
    public async Task DarkDsChosenInTheProfileMenuIsThereFromTheFirstFrameAfterAReload()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        Assert.AreEqual(DarkSurface, await SurfaceAsync(page), "Arranged: a new user starts in Dark.");
        await OpenProfileMenuAsync(page);

        await page.GetByTestId(TestIds.ThemeChoice).GetByLabel("Dark DS").CheckAsync();
        Assert.AreEqual(DarkDsSurface, await SurfaceAsync(page));
        await page.AddInitScriptAsync(RecordFramesScript);
        await page.ReloadAsync();
        await WaitForInventoryRowsAsync(page);
        await WaitForLibraryTokensAsync(page);

        var frames = await page.EvaluateAsync<JsonElement>("() => window.__themeFrames");
        Assert.IsGreaterThan(0, frames.GetArrayLength(), "No frame was recorded.");
        foreach (var frame in frames.EnumerateArray())
        {
            Assert.AreEqual("dark-ds", frame.GetProperty("theme").GetString(), frame.ToString());
            Assert.AreEqual(DarkDsSurface, frame.GetProperty("surface").GetString(), frame.ToString());
        }

        Assert.AreEqual(DarkDsSurface, await SurfaceAsync(page));
        await OpenProfileMenuAsync(page);
        await Expect(page.GetByTestId(TestIds.ThemeChoice).GetByLabel("Dark DS")).ToBeCheckedAsync();
    }

    [TestMethod]
    public async Task AThemeChosenInOneTabReachesTheOtherTabAndItsOpenMenu()
    {
        var page = await OpenScreenAsync(Screen.InventoryViewer, DesktopWidth);
        var otherTab = await NewTabAsync();
        await otherTab.GotoAsync(new Uri(Host.Root, "inventory").AbsoluteUri);
        await WaitForInventoryRowsAsync(otherTab);
        await OpenProfileMenuAsync(otherTab);
        await Expect(otherTab.GetByTestId(TestIds.ThemeChoice).GetByLabel("Dark", new() { Exact = true })).ToBeCheckedAsync();

        await OpenProfileMenuAsync(page);
        await page.GetByTestId(TestIds.ThemeChoice).GetByLabel("Dark DS").CheckAsync();

        await Expect(otherTab.Locator("html")).ToHaveAttributeAsync("data-app-theme", "dark-ds");
        await Expect(otherTab.GetByTestId(TestIds.ThemeChoice).GetByLabel("Dark DS")).ToBeCheckedAsync();
        Assert.AreEqual(DarkDsSurface, await SurfaceAsync(otherTab));
    }

    [TestMethod]
    public async Task ADarkUserOnALightOperatingSystemGetsDarkTokens()
    {
        var page = await OpenAsync(DesktopWidth, ColorScheme.Light);
        await SignInAsync(page, "viewer");
        await WaitForInventoryRowsAsync(page);

        await WaitForLibraryTokensAsync(page);

        Assert.AreEqual(DarkSurface, await SurfaceAsync(page));
    }

    [TestMethod]
    public async Task ADarkUserKeepsDarkTokensWhenTheOperatingSystemSwitchesToLight()
    {
        var page = await OpenAsync(DesktopWidth, ColorScheme.Dark);
        await SignInAsync(page, "viewer");
        await WaitForInventoryRowsAsync(page);
        await WaitForLibraryTokensAsync(page);
        Assert.AreEqual(DarkSurface, await SurfaceAsync(page), "Arranged: Dark before the switch.");

        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });

        Assert.IsTrue(await page.EvaluateAsync<bool>("() => matchMedia('(prefers-color-scheme: light)').matches"), "The emulated switch did not happen.");
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.AreEqual(DarkSurface, await SurfaceAsync(page));
    }

    [TestMethod]
    public async Task TheTokenCheckSeesTheLightTokensWhenTheLibraryIsLeftToFollowTheOperatingSystem()
    {
        var page = await OpenAsync(DesktopWidth, ColorScheme.Dark);
        await SignInAsync(page, "viewer");
        await WaitForInventoryRowsAsync(page);
        await WaitForLibraryTokensAsync(page);

        // What the head script prevents: the library's stored mode gone, so its listener follows the operating system.
        await page.EvaluateAsync("() => localStorage.removeItem('fluentui-blazor:theme-settings')");
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });

        await page.WaitForFunctionAsync(
            "surface => getComputedStyle(document.documentElement).getPropertyValue('--colorNeutralBackground1').trim().toLowerCase() === surface",
            LightSurface);
    }

    private static Task<string> SurfaceAsync(IPage page) =>
        page.EvaluateAsync<string>("() => getComputedStyle(document.documentElement).getPropertyValue('--colorNeutralBackground1').trim().toLowerCase()");

    // The library writes its tokens when blazor.web.js starts; its type ramp is one Dark DS does not override.
    private static async Task WaitForLibraryTokensAsync(IPage page) =>
        await page.WaitForFunctionAsync("() => getComputedStyle(document.documentElement).getPropertyValue('--fontSizeBase300').trim() !== ''");
}
