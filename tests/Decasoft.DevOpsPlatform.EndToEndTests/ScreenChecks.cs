using System.Globalization;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Web.UI;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>Layout, accessibility and visual checks; each returns what it found wrong, so a test can also prove it finds faults.</summary>
internal static class ScreenChecks
{
    public static readonly string[] AccessibilityTags = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"];

    // A pixel counts as changed when a channel moves by more than this, so faint anti-aliasing drift does not count.
    private const int ChannelTolerance = 32;

    // Repeated runs on one machine change 0 pixels; moving the profile menu button 48 px changes 0.034 % (351 pixels at 1280 px).
    private const double ChangedPixelTolerance = 0.0001;

    private const string MeasureScript = """
        ids => {
            const doc = document.documentElement;
            const elements = ids.map(id => {
                const element = document.querySelector(`[data-testid="${id}"]`);
                if (!element) {
                    return { id, found: false };
                }
                const box = element.getBoundingClientRect();
                const x = box.left + box.width / 2;
                const y = box.top + box.height / 2;
                const inViewport = x >= 0 && x < innerWidth && y >= 0 && y < innerHeight;
                const top = inViewport ? document.elementFromPoint(x, y) : null;
                return {
                    id, found: true, left: box.left, top: box.top, width: box.width, height: box.height,
                    visible: element.checkVisibility({ opacityProperty: true, visibilityProperty: true }),
                    onTop: top !== null && (top === element || element.contains(top)),
                };
            });
            return JSON.stringify({ scrollWidth: doc.scrollWidth, clientWidth: doc.clientWidth, viewportHeight: innerHeight, elements });
        }
        """;

    // In the interactive shell Sign out sits in the profile menu, so LayoutTests checks it with the menu open.
    public static string[] KeyElements(Screen screen, int width) => screen switch
    {
        Screen.InventoryAdmin => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.InventoryTitle, TestIds.InventoryScanNow, InventoryList(width)],
        Screen.InventoryViewer => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.InventoryTitle, InventoryList(width)],
        Screen.AccessDenied => [TestIds.LayoutUserName, TestIds.SignOut, TestIds.AccessDeniedTitle],
        Screen.SignedOut => [TestIds.SignedOutTitle],
        _ => throw new ArgumentOutOfRangeException(nameof(screen), screen, null),
    };

    public static bool HasProfileMenu(Screen screen) => screen is Screen.InventoryAdmin or Screen.InventoryViewer;

    private static string InventoryList(int width) => width < BrowserTest.ShellBreakpoint ? TestIds.InventoryCards : TestIds.InventoryGrid;

    public static async Task<IReadOnlyList<string>> LayoutProblemsAsync(IPage page, IReadOnlyList<string> keyElements)
    {
        var json = await page.EvaluateAsync<string>(MeasureScript, keyElements);
        var layout = JsonSerializer.Deserialize<Layout>(json, JsonSerializerOptions.Web)!;
        var problems = new List<string>();
        if (layout.ScrollWidth > layout.ClientWidth)
        {
            problems.Add(Invariant($"The page scrolls sideways: {layout.ScrollWidth} px of content in {layout.ClientWidth} px."));
        }

        var found = new List<Measured>();
        foreach (var element in layout.Elements)
        {
            if (!element.Found)
            {
                problems.Add($"{element.Id} is missing.");
                continue;
            }

            found.Add(element);
            if (!element.Visible || element.Width < 1 || element.Height < 1)
            {
                problems.Add($"{element.Id} is not visible.");
            }

            if (element.Left < 0 || element.Left + element.Width > layout.ClientWidth + 0.5)
            {
                problems.Add(Invariant($"{element.Id} runs past the page's width ({element.Left:0.#} to {element.Left + element.Width:0.#} of {layout.ClientWidth} px)."));
            }

            if (element.Id is TestIds.LayoutUserName or TestIds.SignOut
                && (element.Top < 0 || element.Top + element.Height > layout.ViewportHeight + 0.5 || !element.OnTop))
            {
                problems.Add($"{element.Id} is outside the first screen or covered by another element.");
            }
        }

        for (var i = 0; i < found.Count; i++)
        {
            for (var j = i + 1; j < found.Count; j++)
            {
                var overlapX = Math.Min(found[i].Left + found[i].Width, found[j].Left + found[j].Width) - Math.Max(found[i].Left, found[j].Left);
                var overlapY = Math.Min(found[i].Top + found[i].Height, found[j].Top + found[j].Height) - Math.Max(found[i].Top, found[j].Top);
                if (overlapX > 0.5 && overlapY > 0.5)
                {
                    problems.Add($"{found[i].Id} and {found[j].Id} overlap.");
                }
            }
        }

        return problems;
    }

    public static async Task<IReadOnlyList<string>> AccessibilityProblemsAsync(IPage page)
    {
        var result = await page.RunAxe(new AxeRunOptions
        {
            RunOnly = new RunOnlyOptions { Type = "tag", Values = [.. AccessibilityTags] },
        });
        // Incomplete means axe could not decide (contrast over an image, for one); unchecked is not passed.
        return [.. result.Violations.Select(rule => Describe(rule, rule.Impact))
            .Concat(result.Incomplete.Select(rule => Describe(rule, "undecided, needs a person")))];
    }

    private static string Describe(AxeResultItem rule, string? verdict) =>
        $"{rule.Id} ({verdict}): {rule.Help} at {string.Join("; ", rule.Nodes.Select(node => node.Target?.ToString()))}";

    public static (string Candidate, string Approved) Approve(string name, string candidateDirectory)
    {
        var candidate = Path.Combine(candidateDirectory, name + ".png");
        if (!File.Exists(candidate))
        {
            Assert.Fail($"No candidate {candidate} to approve; {EndToEnd.ApproveFromVariable} must name the screens folder of a run whose images were checked.");
        }

        Directory.CreateDirectory(EndToEnd.BaselineDirectory);
        var approved = Path.Combine(EndToEnd.BaselineDirectory, name + ".png");
        File.Copy(candidate, approved, overwrite: true);
        return (candidate, approved);
    }

    public static async Task<IReadOnlyList<string>> VisualProblemsAsync(IPage page, string name, string artifactsDirectory)
    {
        await page.EvaluateAsync("() => document.fonts.ready");
        var shot = await page.ScreenshotAsync(new()
        {
            FullPage = true,
            Animations = ScreenshotAnimations.Disabled,
            Caret = ScreenshotCaret.Hide,
            Scale = ScreenshotScale.Css,
        });
        var actualPath = Path.Combine(artifactsDirectory, name + ".png");
        await File.WriteAllBytesAsync(actualPath, shot);

        var approvedPath = Path.Combine(EndToEnd.BaselineDirectory, name + ".png");

        if (!File.Exists(approvedPath))
        {
            return [$"No approved image at {approvedPath}. The candidate is {actualPath}: check it, then approve it with {EndToEnd.ApproveFromVariable}={artifactsDirectory}."];
        }

        var approved = Png.Decode(await File.ReadAllBytesAsync(approvedPath));
        var actual = Png.Decode(shot);
        if (approved.Width != actual.Width || approved.Height != actual.Height)
        {
            return [Invariant($"{name} is {actual.Width}x{actual.Height} px; the approved image is {approved.Width}x{approved.Height} px. See {actualPath}.")];
        }

        var diff = new byte[actual.Rgba.Length];
        var changed = 0;
        for (var i = 0; i < actual.Rgba.Length; i += 4)
        {
            var moved = false;
            for (var c = 0; c < 4; c++)
            {
                moved |= Math.Abs(actual.Rgba[i + c] - approved.Rgba[i + c]) > ChannelTolerance;
            }

            // Changed pixels red, unchanged ones a faint copy of the approved image.
            diff[i] = moved ? (byte)255 : (byte)(255 - ((255 - approved.Rgba[i]) / 4));
            diff[i + 1] = moved ? (byte)0 : (byte)(255 - ((255 - approved.Rgba[i + 1]) / 4));
            diff[i + 2] = moved ? (byte)0 : (byte)(255 - ((255 - approved.Rgba[i + 2]) / 4));
            diff[i + 3] = 255;
            changed += moved ? 1 : 0;
        }

        var share = changed / (double)(actual.Width * actual.Height);
        if (share <= ChangedPixelTolerance)
        {
            return [];
        }

        var diffPath = Path.Combine(artifactsDirectory, name + ".diff.png");
        await File.WriteAllBytesAsync(diffPath, new Png(actual.Width, actual.Height, diff).Encode());
        return [Invariant($"{name} differs from the approved image in {changed} pixels ({share:P3}, tolerance {ChangedPixelTolerance:P3}). See {actualPath} and {diffPath}.")];
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private sealed record Layout(double ScrollWidth, double ClientWidth, double ViewportHeight, IReadOnlyList<Measured> Elements);

    private sealed record Measured(string Id, bool Found, double Left, double Top, double Width, double Height, bool Visible, bool OnTop);
}
