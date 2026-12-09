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
        Screen.InventoryAdmin or Screen.InventoryNotConfigured => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.InventoryTitle, TestIds.InventoryScanNow, InventoryList(width)],
        Screen.InventoryViewer => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.InventoryTitle, InventoryList(width)],
        Screen.InventoryScopeAdmin => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.InventoryTitle, TestIds.InventoryScanNow, InventoryList(width)],
        Screen.InventoryScopeApprover or Screen.InventoryScopeRequester => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.InventoryTitle, InventoryList(width)],
        Screen.InventoryEmpty => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.InventoryTitle, TestIds.InventoryEmpty],
        Screen.Projects => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.ProjectsTitle, TestIds.ProjectsNew, TestIds.ProjectCard],
        Screen.Settings => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.SettingsExecution, TestIds.SettingsExecutionToggle],
        Screen.AccessDenied => [TestIds.LayoutUserName, TestIds.SignOut, TestIds.AccessDeniedTitle],
        Screen.SignedOut => [TestIds.SignedOutTitle],
        Screen.MyRequests => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.MyRequestsTitle, TestIds.MyRequestsNew, TestIds.MyRequestsList],
        Screen.NewRequest => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.NewRequestTitle, TestIds.NewRequestForm],
        Screen.RequestRequester => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.RequestTitle, TestIds.RequestActions],
        Screen.Approvals => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.ApprovalsTitle, TestIds.ApprovalsList],
        Screen.ApprovalsReadyToRun => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.ApprovalsTitle, TestIds.ApprovalsList, TestIds.ApprovalsRunList],
        Screen.Notifications => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.NotificationItem],
        Screen.HomeApprover => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.HomeTitle, TestIds.HomeDecideList, TestIds.HomeQuickActions],
        Screen.HomeRequester => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.HomeTitle, TestIds.HomeMineList, TestIds.HomeActivityEmpty, TestIds.HomeQuickActions],
        Screen.HomeViewer => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.HomeTitle, TestIds.HomeQuickActions, TestIds.HomeHowItWorks],
        Screen.Execution => [TestIds.LayoutUserName, TestIds.LayoutEnvironment, TestIds.NotificationBell, TestIds.ExecutionTitle, TestIds.ExecutionReady],
        _ => throw new ArgumentOutOfRangeException(nameof(screen), screen, null),
    };

    public static bool HasProfileMenu(Screen screen) => screen is not (Screen.AccessDenied or Screen.SignedOut);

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

    /// <summary>The Inventory title and its "Not configured" badge: one line, centred on each other, the icon centred in the badge.</summary>
    public static async Task<IReadOnlyList<string>> TitleLineProblemsAsync(IPage page)
    {
        var title = await page.GetByTestId(TestIds.InventoryTitle).BoundingBoxAsync();
        var badge = await page.GetByTestId(TestIds.InventoryNotConfigured).BoundingBoxAsync();
        var icon = await page.GetByTestId(TestIds.InventoryNotConfigured).Locator("svg").BoundingBoxAsync();
        if (title is null || badge is null || icon is null)
        {
            return ["The title, the badge or the badge's icon is not on the page."];
        }

        var problems = new List<string>();
        if (badge.X < title.X + title.Width || badge.Y < title.Y - 0.5 || badge.Y + badge.Height > title.Y + title.Height + 0.5)
        {
            problems.Add(Invariant($"The badge ({Describe(badge)}) is not on the title's line ({Describe(title)})."));
        }

        var offset = Middle(badge) - Middle(title);
        if (Math.Abs(offset) > 1)
        {
            problems.Add(Invariant($"The badge's middle is {offset:0.#} px from the title's."));
        }

        var iconOffset = Middle(icon) - Middle(badge);
        if (Math.Abs(iconOffset) > 1)
        {
            problems.Add(Invariant($"The badge's icon sits {iconOffset:0.#} px from the badge's middle."));
        }

        return problems;
    }

    /// <summary>
    /// The filter buttons match the inputs' height and share one bottom line; beside the inputs (desktop) that line is the
    /// inputs' own bottom, under them (phone) the side-by-side inputs share a line and the buttons sit below.
    /// </summary>
    public static async Task<IReadOnlyList<string>> FilterLineProblemsAsync(IPage page, bool buttonsBesideInputs)
    {
        var form = page.GetByTestId(TestIds.InventoryFilters);
        // Each field's control: the text inputs and the Type select.
        var inputs = await BoxesAsync(form.Locator("fluent-field > [slot='input'], select"));
        var buttons = await BoxesAsync(form.Locator("fluent-button"));
        if (inputs.Count != 3 || buttons.Count != 2)
        {
            return [$"Expected 3 inputs and 2 buttons in the filters; found {inputs.Count} and {buttons.Count}."];
        }

        var problems = new List<string>();
        var inputHeight = inputs[0].Box.Height;
        foreach (var (name, box) in inputs.Skip(1).Concat(buttons))
        {
            if (Math.Abs(box.Height - inputHeight) > 0.5)
            {
                problems.Add(Invariant($"{name} is {box.Height:0.#} px tall; the inputs are {inputHeight:0.#} px."));
            }
        }

        if (Math.Abs(Bottom(buttons[0].Box) - Bottom(buttons[1].Box)) > 0.5)
        {
            problems.Add(Invariant($"{buttons[0].Name} ends at {Bottom(buttons[0].Box):0.#} px and {buttons[1].Name} at {Bottom(buttons[1].Box):0.#} px."));
        }

        if (buttonsBesideInputs)
        {
            foreach (var (name, box) in buttons)
            {
                foreach (var (inputName, input) in inputs)
                {
                    if (Math.Abs(Bottom(box) - Bottom(input)) > 0.5)
                    {
                        problems.Add(Invariant($"{name} ends at {Bottom(box):0.#} px; the input {inputName} at {Bottom(input):0.#} px."));
                    }
                }
            }
        }
        else
        {
            if (Math.Abs(Bottom(inputs[1].Box) - Bottom(inputs[2].Box)) > 0.5)
            {
                problems.Add(Invariant($"The inputs {inputs[1].Name} and {inputs[2].Name} end at {Bottom(inputs[1].Box):0.#} and {Bottom(inputs[2].Box):0.#} px."));
            }

            if (buttons.Any(button => button.Box.Y < Bottom(inputs[2].Box)))
            {
                problems.Add("The buttons are not below the inputs.");
            }
        }

        return problems;
    }

    private static async Task<IReadOnlyList<(string Name, LocatorBoundingBoxResult Box)>> BoxesAsync(ILocator locator)
    {
        var boxes = new List<(string, LocatorBoundingBoxResult)>();
        foreach (var element in await locator.AllAsync())
        {
            var name = (await element.EvaluateAsync<string?>("e => (e.labels?.[0] ?? e.closest('fluent-field')?.querySelector('label') ?? e).textContent"))?.Trim() ?? "?";
            if (await element.BoundingBoxAsync() is { } box)
            {
                boxes.Add((name, box));
            }
        }

        return boxes;
    }

    private static double Middle(LocatorBoundingBoxResult box) => box.Y + (box.Height / 2);

    private static double Bottom(LocatorBoundingBoxResult box) => box.Y + box.Height;

    private static string Describe(LocatorBoundingBoxResult box) => Invariant($"{box.X:0.#},{box.Y:0.#} {box.Width:0.#}x{box.Height:0.#}");

    public static async Task<IReadOnlyList<string>> AccessibilityProblemsAsync(IPage page)
    {
        // The shell scrolls inside its content area, and axe skips the contrast of text scrolled out of view: the
        // viewport grows to fit the content for the run, so the whole page is judged.
        var viewport = page.ViewportSize ?? throw new InvalidOperationException("The page has no fixed viewport.");
        var fullHeight = await page.EvaluateAsync<int>(FullHeightScript);
        await page.SetViewportSizeAsync(viewport.Width, Math.Max(viewport.Height, fullHeight));
        try
        {
            // axe-core doesn't model the top layer and judges a modal's text against the page behind it. That page is made
            // transparent for the run, which keeps its landmarks for axe; its own screens check it with no dialog open.
            await page.EvaluateAsync(HideBehindModalScript);
            var result = await page.RunAxe(new AxeRunOptions
            {
                RunOnly = new RunOnlyOptions { Type = "tag", Values = [.. AccessibilityTags] },
            });
            // Incomplete means axe could not decide (contrast over an image, for one); unchecked is not passed.
            return [.. result.Violations.Select(rule => Describe(rule, rule.Impact))
                .Concat(result.Incomplete.Select(rule => Describe(rule, "undecided, needs a person")))];
        }
        finally
        {
            await page.EvaluateAsync(RestoreBehindModalScript);
            await page.SetViewportSizeAsync(viewport.Width, viewport.Height);
        }
    }

    private const string HideBehindModalScript = """
        () => {
            const modals = [];
            const visit = root => {
                modals.push(...root.querySelectorAll('dialog:modal'));
                for (const element of root.querySelectorAll('*')) {
                    if (element.shadowRoot) {
                        visit(element.shadowRoot);
                    }
                }
            };
            visit(document);
            const kept = new Set();
            for (const modal of modals) {
                for (let node = modal; node; node = node.parentElement ?? node.getRootNode().host) {
                    kept.add(node);
                }
            }
            const hidden = window.__hiddenBehindModal = [];
            for (const node of kept) {
                for (const sibling of node.parentNode?.children ?? []) {
                    if (!kept.has(sibling) && !hidden.some(entry => entry.element === sibling)) {
                        hidden.push({
                            element: sibling,
                            hadStyle: sibling.hasAttribute('style'),
                            value: sibling.style.getPropertyValue('opacity'),
                            priority: sibling.style.getPropertyPriority('opacity'),
                        });
                        sibling.style.setProperty('opacity', '0', 'important');
                    }
                }
            }
        }
        """;

    private const string RestoreBehindModalScript = """
        () => {
            for (const { element, hadStyle, value, priority } of window.__hiddenBehindModal ?? []) {
                if (value) {
                    element.style.setProperty('opacity', value, priority);
                } else {
                    element.style.removeProperty('opacity');
                }
                if (!hadStyle && element.getAttribute('style') === '') {
                    element.removeAttribute('style');
                }
            }
            delete window.__hiddenBehindModal;
        }
        """;

    private const string FullHeightScript = """
        () => Math.ceil(Math.max(document.documentElement.scrollHeight, ...[...document.querySelectorAll('*')]
            .filter(e => e.scrollHeight > e.clientHeight && ['auto', 'scroll'].includes(getComputedStyle(e).overflowY))
            .map(e => innerHeight + e.scrollHeight - e.clientHeight)))
        """;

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
