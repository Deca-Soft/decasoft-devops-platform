using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Projects;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EndToEnd.EnabledVariable)]
public sealed class ProjectPickerTests : BrowserTest
{
    // What Fluent UI Blazor 5.1 calls to focus an input once its first render has been answered.
    private const string LateFocus = "Microsoft.FluentUI.Blazor.Utilities.DomFunctions.focus";

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task AKeyLeftEmptyShowsTheKeyTheNameMakesAndThatKeyIsSaved(int width)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        await page.GetByTestId(TestIds.ProjectsNew).ClickAsync();
        var dialog = ProjectsDialog(page);
        var name = FieldInput(dialog, ProjectField.Name);
        var key = FieldInput(dialog, ProjectField.Key);
        await Expect(dialog).ToContainTextAsync(ProjectKeys.Hint);
        await Expect(name).ToBeFocusedAsync();
        var opened = await ScreenChecks.AccessibilityProblemsAsync(page);

        await name.PressSequentiallyAsync("Ñandú Pagos");
        await Expect(key).ToHaveAttributeAsync("placeholder", "nandu-pagos");
        await Expect(key).ToHaveValueAsync(string.Empty);
        var named = await ScreenChecks.AccessibilityProblemsAsync(page);
        await FooterButton(dialog, "Create project").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        var created = Assert.ContainsSingle(Inventory.Projects.Projects.Where(p => p.Name == "Ñandú Pagos"));
        Assert.AreEqual("nandu-pagos", created.Key);
        Assert.IsEmpty([.. opened, .. named], string.Join(Environment.NewLine, [.. opened, .. named]));
    }

    [TestMethod]
    public async Task AKeyTheAdminTypesIsKeptAndSavedWhateverTheNameBecomes()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        await page.GetByTestId(TestIds.ProjectsNew).ClickAsync();
        var dialog = ProjectsDialog(page);
        var name = FieldInput(dialog, ProjectField.Name);
        var key = FieldInput(dialog, ProjectField.Key);
        await Expect(name).ToBeFocusedAsync();

        await name.PressSequentiallyAsync("Ñandú Pagos");
        await Expect(key).ToHaveAttributeAsync("placeholder", "nandu-pagos");
        await key.FillAsync("nandu");
        await key.BlurAsync();
        await name.FillAsync("Ñandú Pagos Europa");
        await name.BlurAsync();
        await Expect(key).ToHaveAttributeAsync("placeholder", "nandu-pagos-europa");
        await Expect(key).ToHaveValueAsync("nandu");
        await FooterButton(dialog, "Create project").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        var created = Assert.ContainsSingle(Inventory.Projects.Projects.Where(p => p.Key == "nandu"));
        Assert.AreEqual("Ñandú Pagos Europa", created.Name);
    }

    [TestMethod]
    public async Task AKeyTakenByAnotherProjectIsRefusedUnderTheKeyInPlaceOfItsHint()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        await page.GetByTestId(TestIds.ProjectsNew).ClickAsync();
        var dialog = ProjectsDialog(page);
        var projects = Inventory.Projects.Projects.Count;
        var name = FieldInput(dialog, ProjectField.Name);
        // The dialog is in the page before it opens, and until then keys go to New project and are lost.
        await Expect(name).ToBeFocusedAsync();

        await name.PressSequentiallyAsync("Platform!");
        await Expect(FieldInput(dialog, ProjectField.Key)).ToHaveAttributeAsync("placeholder", "platform");
        await Expect(FieldInput(dialog, ProjectField.Key)).ToHaveValueAsync(string.Empty);
        await FooterButton(dialog, "Create project").ClickAsync();

        await Expect(dialog).ToContainTextAsync("A project with this key already exists.");
        await Expect(dialog).Not.ToContainTextAsync(ProjectKeys.Hint);
        Assert.HasCount(projects, Inventory.Projects.Projects);
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task PickingASubscriptionNarrowsTheGroupsAndThePairPickedIsSaved(int width)
    {
        var page = await OpenScreenAsync(Screen.ProjectsDialog, width);
        var billing = ProjectCard(page, "billing");
        var dialog = ProjectsDialog(page);
        var subscription = FieldInput(dialog, ProjectField.Subscription);
        var group = FieldInput(dialog, ProjectField.ResourceGroup);
        var options = dialog.GetByTestId(TestIds.FieldOptions).GetByRole(AriaRole.Option);
        await FillAsync(dialog, ProjectField.Name, "prod");

        await subscription.ClickAsync();
        await Expect(options).ToHaveCountAsync(2);
        await Expect(options.Nth(1)).ToContainTextAsync(ReadableScopes.ProductionName);
        await Expect(options.Nth(1)).ToContainTextAsync(ReadableScopes.Production.ToString("D"));
        if (IsPhone(page))
        {
            await options.Nth(1).ClickAsync();
        }
        else
        {
            await subscription.PressAsync("ArrowDown");
            await subscription.PressAsync("ArrowDown");
            await Expect(subscription).ToHaveAttributeAsync("aria-activedescendant", (await options.Nth(1).GetAttributeAsync("id"))!);
            await subscription.PressAsync("Enter");
        }

        await Expect(subscription).ToHaveValueAsync(ReadableScopes.Production.ToString("D"));
        await Expect(subscription).ToHaveAttributeAsync("aria-expanded", "false");
        await group.ClickAsync();
        await Expect(options).ToHaveCountAsync(2);
        await Expect(options.First).ToContainTextAsync("rg-app-prod");
        await Expect(options.Nth(1)).ToContainTextAsync("rg-sandbox");
        await options.First.ClickAsync();
        await Expect(group).ToHaveValueAsync("rg-app-prod");
        await FooterButton(dialog, "Add environment").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(billing.GetByTestId(TestIds.ProjectEnvironment).Filter(new() { HasText = $"rg-app-prod · subscription {ReadableScopes.Production:D}" })).ToHaveCountAsync(1);
        Assert.AreEqual(1, Host.Scopes.Reads, "The lists are read once, when the dialog opens.");
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task WhenTheListsCannotBeReadTheDialogSaysWhyAndTypedValuesStillSave(int width)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        Host.Scopes.Unavailable = true;
        var billing = ProjectCard(page, "billing");
        await ChooseProjectActionAsync(page, billing, "Add environment");
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);

        await Expect(dialog.GetByTestId(TestIds.ScopesUnavailable)).ToContainTextAsync(ProjectsViewModelMapper.ScopesUnavailable);
        await Expect(FieldInput(dialog, ProjectField.Subscription)).Not.ToHaveAttributeAsync("role", "combobox");
        await Expect(FieldInput(dialog, ProjectField.ResourceGroup)).Not.ToHaveAttributeAsync("role", "combobox");
        var problems = await ScreenChecks.AccessibilityProblemsAsync(page);
        await FillAsync(dialog, ProjectField.Name, "sandbox");
        await FillAsync(dialog, ProjectField.Subscription, WebTests.InMemoryInventory.Subscription.ToString("D"));
        await FillAsync(dialog, ProjectField.ResourceGroup, "rg-sandbox");
        await FooterButton(dialog, "Add environment").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(billing.GetByTestId(TestIds.ProjectEnvironment).Filter(new() { HasText = "rg-sandbox · subscription" })).ToHaveCountAsync(1);
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task TheKindAndTheProductionBoxAreSetByKeyboardAndSavedWithTheEnvironment(int width)
    {
        var page = await OpenScreenAsync(Screen.ProjectsDialog, width);
        var billing = ProjectCard(page, "billing");
        var dialog = ProjectsDialog(page);
        var kind = dialog.GetByTestId(TestIds.EnvironmentKind);
        var production = dialog.GetByTestId(TestIds.EnvironmentProduction);
        await Expect(kind).ToHaveValueAsync(nameof(EnvironmentKind.Prod));
        await Expect(production).ToHaveCountAsync(0);
        await Expect(dialog.GetByTestId(TestIds.EnvironmentProductionLocked)).ToHaveTextAsync(EnvironmentKindChoice.ProductionLockedHint);
        var noteId = await dialog.GetByTestId(TestIds.EnvironmentProductionLocked).GetAttributeAsync("id");
        Assert.IsFalse(string.IsNullOrEmpty(noteId), "A screen reader on the Kind select reads the locked note through its id.");
        await Expect(kind).ToHaveAttributeAsync("aria-describedby", noteId);
        var locked = await ScreenChecks.AccessibilityProblemsAsync(page);
        await FillAsync(dialog, ProjectField.Name, "shared-test");
        await FillAsync(dialog, ProjectField.Subscription, ReadableScopes.Development.ToString("D"));
        await FillAsync(dialog, ProjectField.ResourceGroup, "rg-sandbox");

        await FieldInput(dialog, ProjectField.ResourceGroup).FocusAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(kind).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("ArrowUp");
        await Expect(kind).ToHaveValueAsync(nameof(EnvironmentKind.Test));
        await Expect(production).ToHaveJSPropertyAsync("checked", false);
        await Expect(dialog.GetByTestId(TestIds.EnvironmentProductionLocked)).ToHaveCountAsync(0);
        await Expect(kind).Not.ToHaveAttributeAsync("aria-describedby", new Regex("."));
        await Expect(dialog).ToContainTextAsync(EnvironmentKindChoice.ProductionHint);
        await page.Keyboard.PressAsync("Tab");
        await Expect(production).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Space");
        await Expect(production).ToHaveJSPropertyAsync("checked", true);
        var open = await ScreenChecks.AccessibilityProblemsAsync(page);
        await FooterButton(dialog, "Add environment").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        var row = billing.GetByTestId(TestIds.ProjectEnvironment).Filter(new() { HasText = "Test, treated as production · rg-sandbox · subscription" });
        await Expect(row).ToHaveCountAsync(1);
        var saved = Assert.ContainsSingle(Inventory.Projects.Environments.Where(e => e.ResourceGroup == "rg-sandbox"));
        Assert.AreEqual($"{EnvironmentKind.Test}|True", $"{saved.Kind}|{saved.IsProduction}");
        Assert.IsEmpty([.. locked, .. open], string.Join(Environment.NewLine, [.. locked, .. open]));
    }

    [TestMethod]
    public async Task EditingAnEnvironmentStartsFromItsKindAndEachKindResetsTheProductionBox()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        var row = ProjectCard(page, "billing").GetByTestId(TestIds.ProjectEnvironment).Filter(new() { HasText = "rg-billing · subscription" });
        await row.Locator("fluent-button").Filter(new() { HasText = "Edit" }).ClickAsync();
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);
        var kind = dialog.GetByTestId(TestIds.EnvironmentKind);
        var production = dialog.GetByTestId(TestIds.EnvironmentProduction);
        var locked = dialog.GetByTestId(TestIds.EnvironmentProductionLocked);
        await Expect(kind).ToHaveValueAsync(nameof(EnvironmentKind.Prod));
        await Expect(locked).ToHaveCountAsync(1);

        await kind.SelectOptionAsync(new SelectOptionValue { Label = "Development" });
        await production.ClickAsync();
        await Expect(production).ToHaveJSPropertyAsync("checked", true);
        await kind.SelectOptionAsync(new SelectOptionValue { Label = "Production" });
        await Expect(production).ToHaveCountAsync(0);
        await kind.SelectOptionAsync(new SelectOptionValue { Label = "Development" });
        await Expect(production).ToHaveJSPropertyAsync("checked", false);
        await FooterButton(dialog, "Save environment").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(row).ToContainTextAsync("Development · rg-billing");
        var saved = Assert.ContainsSingle(Inventory.Projects.Environments.Where(e => e.ResourceGroup == "rg-billing"));
        Assert.AreEqual($"{EnvironmentKind.Dev}|False", $"{saved.Kind}|{saved.IsProduction}");
    }

    [TestMethod]
    public async Task EditingAnEnvironmentWhoseGroupThePlatformCannotReadKeepsItAsTypedWithANote()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        var row = ProjectCard(page, "billing").GetByTestId(TestIds.ProjectEnvironment).Filter(new() { HasText = "rg-billing · subscription" });

        await row.Locator("fluent-button").Filter(new() { HasText = "Edit" }).ClickAsync();
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);

        var group = FieldInput(dialog, ProjectField.ResourceGroup);
        var note = dialog.GetByTestId(TestIds.FieldNote);
        await Expect(group).ToHaveValueAsync("rg-billing");
        await Expect(note).ToHaveCountAsync(1);
        await Expect(note).ToHaveTextAsync(ProjectsViewModelMapper.NotListed);
        await Expect(group).ToHaveAttributeAsync("aria-describedby", (await note.GetAttributeAsync("id"))!);
        await Expect(FieldInput(dialog, ProjectField.Subscription)).Not.ToHaveAttributeAsync("aria-describedby", new Regex("."));
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task TheDialogStaysPutWhileItsListsLoadOpenAndClose(int width)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        Host.Scopes.Hold();
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
        var dialog = ProjectsDialog(page);
        var group = FieldInput(dialog, ProjectField.ResourceGroup);
        var options = dialog.GetByTestId(TestIds.FieldOptions).GetByRole(AriaRole.Option);
        await Expect(dialog.GetByTestId(TestIds.ScopesLoading)).ToHaveTextAsync("Loading the lists…");
        var loading = await DialogTopAsync(dialog);

        Host.Scopes.Release();
        await WaitForScopeListsAsync(dialog);
        var loaded = await DialogTopAsync(dialog);
        await group.ClickAsync();
        await Expect(options).ToHaveCountAsync(4);
        var open = await DialogTopAsync(dialog);
        for (var i = 0; i < 4; i++)
        {
            await group.PressAsync("ArrowDown");
        }

        await Expect(options.Last).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(options.Last).ToBeInViewportAsync(new() { Ratio = 1 });
        await group.PressAsync("Escape");
        await Expect(options).ToHaveCountAsync(0);
        var closed = await DialogTopAsync(dialog);

        Assert.AreEqual(loading, loaded, 0.5, "The dialog moved when the lists finished loading.");
        Assert.AreEqual(loaded, open, 0.5, "The dialog moved when the list opened.");
        Assert.AreEqual(open, closed, 0.5, "The dialog moved when the list closed.");
    }

    [TestMethod]
    [DataRow("listed")]
    [DataRow("cut short")]
    [DataRow("unreadable")]
    public async Task TheFieldsStayPutWhenTheListsFinishLoadingAndSitEvenlyApart(string answer)
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        Host.Scopes.Hold();
        Host.Scopes.Capped = answer == "cut short";
        Host.Scopes.Unavailable = answer == "unreadable";
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
        var dialog = ProjectsDialog(page);
        await Expect(dialog.GetByTestId(TestIds.ScopesLoading)).ToBeVisibleAsync();
        var loading = await FieldTopsAsync(dialog);

        Host.Scopes.Release();
        await WaitForScopeListsAsync(dialog);
        await Expect(dialog.GetByTestId(TestIds.ScopesCapped)).ToHaveCountAsync(answer == "cut short" ? 1 : 0);
        await Expect(dialog.GetByTestId(TestIds.ScopesUnavailable)).ToHaveCountAsync(answer == "unreadable" ? 1 : 0);
        var loaded = await FieldTopsAsync(dialog);

        for (var i = 0; i < loading.Length; i++)
        {
            Assert.AreEqual(loading[i], loaded[i], 0.5, $"Field {i + 1} moved when the lists finished loading.");
        }

        Assert.AreEqual(loaded[1] - loaded[0], loaded[2] - loaded[1], 0.5, "The fields are not evenly spaced.");
    }

    [TestMethod]
    [DataRow(DesktopWidth, 800, true)]
    [DataRow(DesktopWidth, ShortHeight, false)]
    [DataRow(844, 390, false)]
    public async Task TheDialogOpensBelowTheHeaderOnlyWhereTheWindowIsTallEnough(int width, int height, bool belowHeader)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        await page.SetViewportSizeAsync(width, height);
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);

        var header = await page.Locator(".app-header").First.BoundingBoxAsync() ?? throw new InvalidOperationException("No app header.");
        var top = await DialogTopAsync(dialog);

        Assert.AreEqual(belowHeader, top >= header.Y + header.Height, $"The dialog starts at {top} px; the header ends at {header.Y + header.Height} px.");
    }

    [TestMethod]
    [DataRow(DesktopWidth, ShortHeight, false)]
    [DataRow(DesktopWidth, ShortHeight, true)]
    [DataRow(844, 390, false)]
    public async Task ArrowingToTheLastOfManyGroupsBringsItIntoView(int width, int height, bool capped)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        await page.SetViewportSizeAsync(width, height);
        Host.Scopes.Crowded = true;
        Host.Scopes.Capped = capped;
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);
        var group = FieldInput(dialog, ProjectField.ResourceGroup);
        var options = dialog.GetByTestId(TestIds.FieldOptions).GetByRole(AriaRole.Option);
        await group.ClickAsync();
        await Expect(options).ToHaveCountAsync(14);

        for (var i = 0; i < 14; i++)
        {
            await group.PressAsync("ArrowDown");
        }

        await Expect(options.Last).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(options.Last).ToBeInViewportAsync(new() { Ratio = 1 });
    }

    [TestMethod]
    public async Task EscapeClosesTheListFirstAndTheDialogSecond()
    {
        var page = await OpenScreenAsync(Screen.ProjectsScopePicker, DesktopWidth);
        var dialog = ProjectsDialog(page);
        var group = FieldInput(dialog, ProjectField.ResourceGroup);

        await group.PressAsync("Escape");

        await Expect(group).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(dialog.GetByTestId(TestIds.FieldOptions)).ToHaveCountAsync(0);
        await Expect(group).ToBeVisibleAsync();
        await group.PressAsync("Escape");
        await Expect(dialog).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task EscapeWhenNothingInTheListMatchesClosesOnlyTheListAndKeepsWhatWasTyped()
    {
        var page = await OpenScreenAsync(Screen.ProjectsDialog, DesktopWidth);
        var dialog = ProjectsDialog(page);
        var group = FieldInput(dialog, ProjectField.ResourceGroup);
        var status = dialog.GetByRole(AriaRole.Status).Filter(new() { HasText = "Nothing in the list matches" });
        await group.PressSequentiallyAsync("rg-nowhere");
        await Expect(status).ToHaveCountAsync(1);

        await group.PressAsync("Escape");

        await Expect(status).ToHaveCountAsync(0);
        await Expect(group).ToHaveValueAsync("rg-nowhere");
        await group.PressAsync("Escape");
        await Expect(dialog).ToHaveCountAsync(0);
    }

    [TestMethod]
    [DataRow(DesktopWidth)]
    [DataRow(PhoneWidth)]
    public async Task ListsCutShortSaySoAndTypingStaysOpen(int width)
    {
        var page = await OpenScreenAsync(Screen.Projects, width);
        Host.Scopes.Capped = true;
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);

        await Expect(dialog.GetByTestId(TestIds.ScopesCapped)).ToHaveTextAsync(ProjectsViewModelMapper.ScopesCapped);
        await Expect(dialog.GetByTestId(TestIds.ScopesUnavailable)).ToHaveCountAsync(0);
        await Expect(FieldInput(dialog, ProjectField.ResourceGroup)).ToHaveAttributeAsync("role", "combobox");
        var problems = await ScreenChecks.AccessibilityProblemsAsync(page);

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public async Task InListsCutShortAGroupNotListedIsSaidToBeMaybePastTheCut()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        Host.Scopes.Capped = true;
        var row = ProjectCard(page, "billing").GetByTestId(TestIds.ProjectEnvironment).Filter(new() { HasText = "rg-billing · subscription" });

        await row.Locator("fluent-button").Filter(new() { HasText = "Edit" }).ClickAsync();
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);

        await Expect(dialog.GetByTestId(TestIds.FieldNote)).ToHaveTextAsync(ProjectsViewModelMapper.NotListedCapped);
        await Expect(FieldInput(dialog, ProjectField.ResourceGroup)).ToHaveValueAsync("rg-billing");
    }

    [TestMethod]
    public async Task AGroupListedTwiceStillOpensTheList()
    {
        var page = await OpenScreenAsync(Screen.Projects, DesktopWidth);
        Host.Scopes.Repeated = true;
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);

        await FieldInput(dialog, ProjectField.ResourceGroup).ClickAsync();

        await Expect(dialog.GetByTestId(TestIds.FieldOptions).GetByRole(AriaRole.Option)).ToHaveCountAsync(5);
        await FieldInput(dialog, ProjectField.ResourceGroup).PressSequentiallyAsync("rg-app");
        await Expect(dialog.GetByTestId(TestIds.FieldOptions).GetByRole(AriaRole.Option)).ToHaveCountAsync(2);
    }

    [TestMethod]
    [DataRow(ProjectField.Subscription, "contoso-nowhere-typed")]
    [DataRow(ProjectField.ResourceGroup, "rg-nowhere-typed")]
    public async Task EveryTypedCharacterStaysWhenTheDialogsRendersArriveLate(string field, string typed)
    {
        var (page, circuit) = await OpenProjectsOverASlowCircuitAsync();
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);
        var input = FieldInput(dialog, field);

        await input.PressSequentiallyAsync(typed, new() { Delay = KeyGapMilliseconds });

        await Expect(input).ToHaveValueAsync(typed);
        Assert.AreEqual(1, circuit.Connections, "The circuit's socket went through the delaying route.");
        Assert.IsGreaterThan(0, circuit.DelayedFrames, "The server's frames were held.");
    }

    [TestMethod]
    public async Task AnArrowKeyOnTheKindWhileRendersArriveLateStepsFromTheKindShown()
    {
        var (page, circuit) = await OpenProjectsOverASlowCircuitAsync();
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);
        var kind = dialog.GetByTestId(TestIds.EnvironmentKind);
        var production = dialog.GetByTestId(TestIds.EnvironmentProduction);
        await kind.SelectOptionAsync(nameof(EnvironmentKind.Dev));
        await Expect(production).ToHaveJSPropertyAsync("checked", false);
        await kind.FocusAsync();
        await circuit.SettleAsync();
        circuit.Hold();
        var settled = circuit.RenderBatchesSent;

        await page.Keyboard.PressAsync("ArrowDown");
        var first = await circuit.RendersAfterAsync(settled);
        await page.Keyboard.PressAsync("ArrowDown");
        await circuit.RendersAfterAsync(first);
        circuit.ReleaseThroughBatch(first);
        await WaitForAsync(() => circuit.RenderBatchesApplied >= first, "the browser to apply the first key's renders");
        await page.Keyboard.PressAsync("ArrowDown");
        circuit.ReleaseAll();

        await Expect(kind).ToHaveValueAsync(nameof(EnvironmentKind.Other));
        await Expect(production).ToHaveJSPropertyAsync("checked", false);
        Assert.AreEqual(1, circuit.Connections, "The circuit's socket went through the delaying route.");
    }

    [TestMethod]
    public async Task TypingInTheKeyBeforeTheNamesLateFocusArrivesStaysInTheKey()
    {
        var (page, circuit) = await OpenProjectsOverASlowCircuitAsync();
        await circuit.SettleAsync();
        circuit.HoldFrom(LateFocus);
        await page.GetByTestId(TestIds.ProjectsNew).ClickAsync();
        var dialog = ProjectsDialog(page);
        var name = FieldInput(dialog, ProjectField.Name);
        var key = FieldInput(dialog, ProjectField.Key);
        await Expect(key).ToBeVisibleAsync();

        await key.ClickAsync();
        await page.Keyboard.TypeAsync("pag");
        circuit.ReleaseAll();
        await circuit.QuietAsync();
        await page.Keyboard.TypeAsync("os");

        await Expect(key).ToHaveValueAsync("pagos");
        await Expect(name).ToHaveValueAsync(string.Empty);
        Assert.AreEqual(1, circuit.Connections, "The circuit's socket went through the delaying route.");
        Assert.IsTrue(await page.EvaluateAsync<bool>($"typeof {LateFocus} === 'function'"), $"{LateFocus} is not what Fluent calls any more.");
        Assert.IsFalse(circuit.HeldFromMarker, "Fluent's late focus was sent.");
    }

    [TestMethod]
    public async Task ABackspaceSentBeforeAGroupsPickArrivesLeavesTheBoxesShowingWhatIsSaved()
    {
        var (page, circuit, dialog) = await OpenAGroupPickAsync("late-backspace");
        circuit.Hold();
        var settled = circuit.RenderBatchesSent;

        await page.Keyboard.PressAsync("Enter");
        var picked = await circuit.RendersAfterAsync(settled);
        await page.Keyboard.PressAsync("Backspace");
        await circuit.RendersAfterAsync(picked);
        circuit.ReleaseAll();

        await AssertShownIsSavedAsync(circuit, dialog, "late-backspace");
    }

    [TestMethod]
    public async Task ASubscriptionTypedBeforeAGroupsPickFillsItArrivesShowsWhatIsSaved()
    {
        var (page, circuit, dialog) = await OpenAGroupPickAsync("late-fill");
        circuit.Hold();
        var settled = circuit.RenderBatchesSent;

        await page.Keyboard.PressAsync("Enter");
        var picked = await circuit.RendersAfterAsync(settled);
        await FieldInput(dialog, ProjectField.Subscription).PressSequentiallyAsync(ReadableScopes.Development.ToString("D"));
        await circuit.RendersAfterAsync(picked);
        circuit.ReleaseAll();

        await AssertShownIsSavedAsync(circuit, dialog, "late-fill");
    }

    [TestMethod]
    public async Task TabbingOnBeforeASubscriptionsPickArrivesLeavesFocusAndTypingInTheNextBox()
    {
        var (page, circuit) = await OpenProjectsOverASlowCircuitAsync();
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);
        var subscription = FieldInput(dialog, ProjectField.Subscription);
        var group = FieldInput(dialog, ProjectField.ResourceGroup);
        var options = dialog.GetByTestId(TestIds.FieldOptions).GetByRole(AriaRole.Option);
        await subscription.ClickAsync();
        await Expect(options).ToHaveCountAsync(2);
        await subscription.PressAsync("ArrowDown");
        await subscription.PressAsync("ArrowDown");
        await Expect(options.Nth(1)).ToHaveAttributeAsync("aria-selected", "true");
        await circuit.SettleAsync();
        circuit.Hold();
        var settled = circuit.RenderBatchesSent;

        await page.Keyboard.PressAsync("Enter");
        var picked = await circuit.RendersAfterAsync(settled);
        await page.Keyboard.PressAsync("Tab");
        await page.Keyboard.TypeAsync("rg-typed");
        await circuit.RendersAfterAsync(picked);
        circuit.ReleaseAll();
        await circuit.QuietAsync();
        await page.Keyboard.TypeAsync("-2");

        await Expect(group).ToHaveValueAsync("rg-typed-2");
        await Expect(group).ToBeFocusedAsync();
        await Expect(subscription).ToHaveValueAsync(ReadableScopes.Production.ToString("D"));
    }

    [TestMethod]
    public async Task KeysTypedAsAGroupsPickArrivesLandInTheBoxDrawnForIt()
    {
        var (page, circuit, dialog) = await OpenAGroupPickAsync("keys-on-arrival");
        var group = FieldInput(dialog, ProjectField.ResourceGroup);
        circuit.Hold();
        var settled = circuit.RenderBatchesSent;

        await page.Keyboard.PressAsync("Enter");
        var picked = await circuit.RendersAfterAsync(settled);
        circuit.ReleaseThroughBatch(picked);
        await WaitForAsync(() => circuit.RenderBatchesApplied >= picked, "the browser to apply the pick's renders");
        await page.Keyboard.TypeAsync("-2");
        circuit.ReleaseAll();
        await circuit.QuietAsync();

        await Expect(group).ToHaveValueAsync("rg-app-prod-2");
        await Expect(group).ToBeFocusedAsync();
    }

    [TestMethod]
    public async Task FocusMovedOffTheBoxBeforeAGroupsPickArrivesStaysWhereItWent()
    {
        var (page, circuit, dialog) = await OpenAGroupPickAsync("focus-moved-off");
        var group = FieldInput(dialog, ProjectField.ResourceGroup);
        circuit.Hold();
        var settled = circuit.RenderBatchesSent;

        await page.Keyboard.PressAsync("Enter");
        await circuit.RendersAfterAsync(settled);
        await group.BlurAsync();
        circuit.ReleaseAll();
        await circuit.QuietAsync();

        await Expect(group).ToHaveValueAsync("rg-app-prod");
        await Expect(group).Not.ToBeFocusedAsync();
        await Expect(FieldInput(dialog, ProjectField.Subscription)).Not.ToBeFocusedAsync();
    }

    [TestMethod]
    public async Task AKeyTypedBeforeTheNamesSuggestionsArriveIsTheKeyShownAndSaved()
    {
        var (page, circuit) = await OpenProjectsOverASlowCircuitAsync();
        await page.GetByTestId(TestIds.ProjectsNew).ClickAsync();
        var dialog = ProjectsDialog(page);
        var name = FieldInput(dialog, ProjectField.Name);
        var key = FieldInput(dialog, ProjectField.Key);
        await Expect(name).ToBeFocusedAsync();
        await circuit.SettleAsync();
        circuit.Hold();
        var settled = circuit.RenderBatchesSent;

        await page.Keyboard.TypeAsync("Pagos");
        await circuit.RendersAfterAsync(settled);
        await key.ClickAsync();
        await page.Keyboard.TypeAsync("core");
        circuit.ReleaseAll();
        await circuit.QuietAsync();
        await page.Keyboard.TypeAsync("s");
        await circuit.QuietAsync();
        var shown = await key.InputValueAsync();
        await FooterButton(dialog, "Create project").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        Assert.AreEqual("cores", shown);
        var created = Assert.ContainsSingle(Inventory.Projects.Projects.Where(p => p.Name == "Pagos"));
        Assert.AreEqual("cores", created.Key);
    }

    [TestMethod]
    public async Task KeysTypedInTheKeyWhileOnlyTheNamesRendersHaveArrivedAreAllShownAndSaved()
    {
        var (page, circuit) = await OpenProjectsOverASlowCircuitAsync();
        await page.GetByTestId(TestIds.ProjectsNew).ClickAsync();
        var dialog = ProjectsDialog(page);
        var name = FieldInput(dialog, ProjectField.Name);
        var key = FieldInput(dialog, ProjectField.Key);
        await Expect(name).ToBeFocusedAsync();
        // With every frame held, the name reached the form only after the typing in the key, so no key was made from it;
        // frames pass until the key the name makes is drawn.
        await circuit.QuietAsync();
        circuit.HoldFrom("pagos");
        var settled = circuit.RenderBatchesSent;

        await page.Keyboard.TypeAsync("Pagos");
        await WaitForAsync(() => circuit.HeldFromMarker, "the render of the key the name makes");
        var named = await circuit.RendersAfterAsync(settled);
        await key.ClickAsync();
        await page.Keyboard.TypeAsync("core");
        circuit.ReleaseThroughBatch(named);
        await WaitForAsync(() => circuit.RenderBatchesApplied >= named, "the browser to apply the name's renders");
        await page.Keyboard.TypeAsync("s");
        circuit.ReleaseAll();
        await circuit.QuietAsync();
        var shown = await key.InputValueAsync();
        await FooterButton(dialog, "Create project").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        Assert.AreEqual("cores", shown);
        var created = Assert.ContainsSingle(Inventory.Projects.Projects.Where(p => p.Name == "Pagos"));
        Assert.AreEqual("cores", created.Key);
    }

    /// <summary>Add environment over a slow circuit, settled, with "rg-app" typed and rg-app-prod, under Production, active.</summary>
    private async Task<(IPage Page, DelayedCircuit Circuit, ILocator Dialog)> OpenAGroupPickAsync(string name)
    {
        var (page, circuit) = await OpenProjectsOverASlowCircuitAsync();
        await ChooseProjectActionAsync(page, ProjectCard(page, "billing"), "Add environment");
        var dialog = ProjectsDialog(page);
        await WaitForScopeListsAsync(dialog);
        await FillAsync(dialog, ProjectField.Name, name);
        var group = FieldInput(dialog, ProjectField.ResourceGroup);
        var options = dialog.GetByTestId(TestIds.FieldOptions).GetByRole(AriaRole.Option);
        await group.PressSequentiallyAsync("rg-app");
        await Expect(options.First).ToContainTextAsync("rg-app-prod");
        await group.PressAsync("ArrowDown");
        await Expect(options.First).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(FieldInput(dialog, ProjectField.Subscription)).ToHaveValueAsync(string.Empty);
        await circuit.SettleAsync();
        return (page, circuit, dialog);
    }

    private async Task AssertShownIsSavedAsync(DelayedCircuit circuit, ILocator dialog, string name)
    {
        await circuit.QuietAsync();
        var shown = $"{await FieldInput(dialog, ProjectField.ResourceGroup).InputValueAsync()} | {await FieldInput(dialog, ProjectField.Subscription).InputValueAsync()}";

        await FooterButton(dialog, "Add environment").ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        var saved = Assert.ContainsSingle(Inventory.Projects.Environments.Where(e => e.Name == name));
        Assert.AreEqual(shown, $"{saved.ResourceGroup} | {saved.SubscriptionId:D}", "The boxes showed one pair and another was saved.");
    }

    // Each field's drawn box, not FieldInput: the Fluent text input's own input sits a border's width inside it.
    private static async Task<double[]> FieldTopsAsync(ILocator dialog) =>
    [
        await TopAsync(dialog.Locator($"[data-field='{ProjectField.Name}']")),
        await TopAsync(dialog.Locator($"[data-field='{ProjectField.Subscription}']")),
        await TopAsync(dialog.Locator($"[data-field='{ProjectField.ResourceGroup}']")),
    ];

    private static ILocator FooterButton(ILocator dialog, string text) =>
        dialog.Locator("fluent-button").Filter(new() { HasTextRegex = new Regex($@"^\s*{Regex.Escape(text)}\s*$") });
}
