### Component map

Screen element → what renders it. v5 names from the library's migration guides on the `dev` branch
([docs source](https://github.com/microsoft/fluentui-blazor/tree/dev/examples/Demo/FluentUI.Demo.Client/Documentation));
the docs site is <https://www.fluentui-blazor.net> (v4 at v4.fluentui-blazor.net). Most examples on the
web are still v4: translate them with the last table, never copy a v4 name. API names below were checked
against the `v5.1.0` tag; an enum value this map does not spell out is unchecked, so confirm it in the
installed package and fix this file.

#### Setup (once, in the Web host)

| Piece | Where |
| --- | --- |
| Packages `Microsoft.FluentUI.AspNetCore.Components` and `Microsoft.FluentUI.AspNetCore.Components.Icons` | Versions in `Directory.Packages.props`; commit the rewritten `packages.lock.json` files (CLAUDE.md "Traps") |
| `AddFluentUIComponents()` | `Program.cs` of the Web host |
| `@using Microsoft.FluentUI.AspNetCore.Components` and `@using Icons = Microsoft.FluentUI.AspNetCore.Components.Icons` | `_Imports.razor` of Web.UI and the host |
| Library stylesheet | No link of its own: the host's `Decasoft.DevOpsPlatform.Hosts.Web.styles.css` (the scoped-CSS bundle) `@import`s the library's `bundle.scp.css`. `App.razor` links that bundle, then `theme.css` |
| `<FluentProviders />` (dialogs, tooltips, toasts) | Once, at the end of the interactive shell layout |
| `<FluentMessageBarProvider Section="page" />` | Once, at the top of the shell's content area above `@Body` (`MainLayout.MessageBarSection`); `FluentProviders` does not include it. A page that needs service bars under its own command bar places a second provider with its own `Section` there |

`MainLayout` branches on render mode (`RendererInfo.IsInteractive`). Rendered statically (AccessDenied,
SignedOut, Error, NotFound requested directly) it is a plain shell: HTML and token classes, brand, the
signed-in user's name and the sign-out form, no Fluent component. It stays one file because the `SignedIn`
policy may live only in `MainLayout.razor`. NotFound is also the interactive router's not-found page, so
after a client-side navigation it renders inside the Fluent shell.

The library's default styles set `body { height: 100dvh; overflow: hidden }`
([styles](https://github.com/microsoft/fluentui-blazor/blob/dev/examples/Demo/FluentUI.Demo.Client/Documentation/General/Styles.md)):
the shell must scroll its content area, and the plain layout of the static pages must scroll on a phone.

#### Injection

What a component may inject and which Fluent base class it may derive from are decided in docs/17 "UI
component library"; read the list there. In practice: compose Fluent components inside an app component
derived from `ComponentBase`, never derive from `FluentComponentBase`, and a dialog's content component is
the one place a Fluent base class appears.

#### Shell and navigation

| Element | v5 | Notes |
| --- | --- | --- |
| App shell | `FluentLayout` + `FluentLayoutItem Area="LayoutArea.Header/Navigation/Content"` | Its mobile switch defaults to 768 px (`DEFAULT_MOBILE_BREAKDOWN_WIDTH`): set `MobileBreakdownWidth="640"` to match the app's breakpoint |
| Menu button | `FluentLayoutHamburger` | `Display` defaults to `HamburgerDisplay.MobileOnly`; change it if the nav also collapses on desktop |
| Nav | `FluentNav`, `FluentNavSectionHeader`, `FluentNavItem` (`Href`, `Match`, `IconRest`/`IconActive`), `FluentNavCategory` for groups | Regular icon at rest, filled when active |
| Profile menu | A native `<button popovertarget>` and `<div popover>` styled with tokens, **not** `FluentProfileMenu` | `FluentProfileMenu`'s trigger pairs `aria-haspopup` with `aria-controls`, which axe always reports as undecided, and the suite fails on undecided results. Sign out stays a form POST (`patterns.md`). The trigger shows name, role and a `FluentAvatar` with initials (`aria-hidden`: the name already names the button) |
| Environment badge | `FluentBadge` with the `env-badge` class | The app's `--appEnvBadge*` tokens, uppercase 11 px (`tokens.md`), not the library's yellow palette |
| Breadcrumb | **No breadcrumb component in v5**: a `<nav aria-label="Breadcrumb">` with an `<ol>`, links, a 16 px `ChevronRight` `FluentIcon` (`aria-hidden`) between items and `aria-current="page"` on the last | Inventory, DOP-71 (`patterns.md`) |
| Page title | `<h1>` with token classes, or `FluentText As="TextTag.H1"` | One per page |
| Command bar | **No `FluentToolbar` in v5**: a horizontal `FluentStack` of `FluentButton Appearance="ButtonAppearance.Subtle"`, `FluentDivider` between groups | The v5 replacement has no arrow-key navigation; Tab through the buttons |

#### Actions and feedback

| Element | v5 | Notes |
| --- | --- | --- |
| Buttons | `FluentButton` with `ButtonAppearance` Primary, Default, Outline, Subtle, Transparent; `FluentAnchorButton` for navigation | Icon-only: `IconOnly` plus `Title`, which gives the accessible name |
| Disabled with a reason | `FluentButton` `DisabledFocusable` + `Tooltip` | Focusable so keyboard users reach the tooltip |
| Page state bar | `FluentMessageBar` (`Intent="MessageBarIntent..."`), or `INotificationService.Show*BarAsync` into an explicitly placed `FluentMessageBarProvider Section="..."` | Inline markup for states the page always knows; the service for results of an action |
| Toast | `INotificationService.ShowSuccessToastAsync` / `ShowToastAsync` | No `IToastService` in v5 |
| Confirmation, approve, reject | `IDialogService.ShowDialogAsync<TDialog>` with `DialogOptions` (header title, primary and secondary footer actions); the content component inherits `FluentDialogInstance` | The footer defaults to localized "OK"/"Cancel": always set `Footer.PrimaryAction.Label` to the verb ("Approve change"), per the copy rules |
| Drawer, side panel | `IDialogService.ShowDrawerAsync<TDialog>` | |
| Status, risk | `FluentBadge` (`Appearance`, `Color`, `Content`, `IconStart`) | Text in `Content`; no `OnClick` in v5 |
| Count | `FluentCounterBadge` | Neutral; red only with DOP-56 |
| Tooltip | `Tooltip` parameter or `FluentTooltip` | Extra information only |
| Loading | `FluentSkeleton`, `FluentSpinner`, `FluentProgressBar` | `patterns.md` "Loading" |

#### Forms

| Element | v5 | Notes |
| --- | --- | --- |
| Form | Plain `EditForm` | `FluentEditForm` was removed |
| Label, hint, error | The input's own `Label`, `Required`, `Message` parameters, or `FluentField` around it | Replaces `FluentValidationMessage` |
| Text, search | `FluentTextInput` | Replaces `FluentTextField` and `FluentSearch`; `maxlength` as the service enforces |
| Multi-line | `FluentTextArea` | |
| Choice | `FluentSelect<TOption, TValue>`, `FluentCombobox<TOption, TValue>` | `@bind-Value`. **Not where axe runs**: in 5.1 `FluentSelect`'s combobox pairs `aria-haspopup` with `aria-controls`, which axe always reports as undecided (checked on Inventory, DOP-71), so the Type filter is a native `<select>` styled like the text inputs, with a `ChevronDown` icon over it rather than a background image (axe cannot judge text over an image) |
| On/off | `FluentSwitch` | |

#### Content

| Element | What | Notes |
| --- | --- | --- |
| Card | `FluentCard` | One object per card |
| Tabs | `FluentTabs` / `FluentTab` | Count as an informative badge in the tab |
| Grid, sort, paging | **QuickGrid + `Paginator`, styled with tokens** | Decided (docs/17); `FluentDataGrid` only with a recorded decision |
| Card list under 640 px | Own markup over the same rows, token classes | |
| Diff | Own component, tokens only | Text, never `MarkupString` |
| What-if list | Own component + `FluentBadge` | Azure text is untrusted |
| Risk meter | Own component, status tokens | A word next to it, never colour alone |
| Phone action bar | Own CSS + `FluentButton` | |
| Avatar | `FluentAvatar` | |
| Static SSR pages | Plain HTML + token classes, in their own plain layout | The library requires interactivity for its components ([installation](https://github.com/microsoft/fluentui-blazor/blob/dev/examples/Demo/FluentUI.Demo.Client/Documentation/GetStarted/Installation.md)) |

#### Icons

`<FluentIcon Value="@(new Icons.Regular.Size20.Home())" />`. In v5 the default colour is `currentColor`
(v4 used the accent), so an icon follows its text; set a colour through a token class when it must
differ. Fluent System Icons: Regular for actions and wayfinding, Filled for selected states; 20 px in nav
and buttons, 16 px in dense rows and badges; 12 px only for information, never for something clickable
([iconography](https://fluent2.microsoft.design/iconography)). Name icons after what they show.

#### v4 names you will meet in examples

| v4 | v5 |
| --- | --- |
| `FluentDesignTheme`, `FluentDesignSystemProvider`, `OfficeColor`, `DesignThemeModes` | CSS variables, `data-theme` / `IThemeService` (`tokens.md`) |
| `FluentToastProvider`, `FluentDialogProvider`, `FluentTooltipProvider` | `FluentProviders` (message bars still need their own `FluentMessageBarProvider Section`) |
| Panels (`ShowPanelAsync`) | `ShowDrawerAsync<TDialog>` |
| `MessageIntent` | `MessageBarIntent` |
| `FluentMainLayout`, `FluentHeader`, `FluentBodyContent`, `FluentFooter` | `FluentLayout` + `FluentLayoutItem` |
| `FluentNavMenu`, `FluentNavGroup`, `FluentNavLink` | `FluentNav`, `FluentNavCategory`, `FluentNavItem` |
| `FluentTextField`, `FluentSearch` | `FluentTextInput` |
| `FluentValidationMessage` | Input `Message` / `FluentField` |
| `FluentEditForm` | `EditForm` |
| `FluentProgressRing` | `FluentSpinner` |
| `FluentLabel` (typography) | `FluentText` |
| `FluentToolbar` | `FluentStack` + `FluentDivider` |
| `IToastService`, `IMessageService` | `INotificationService` |
| `CommunicationToast`, `ConfirmationToast`, `ProgressToast` | Removed; `ShowProgressToastAsync` for progress |
| `FluentFlipper`, `FluentHorizontalScroll`, `FluentCollapsibleRegion` | Removed |

#### Styling library components

Fluent components no longer carry the scoped-CSS attribute and render as web components, so a page's
`.razor.css` does not style their insides and `::deep` aimed at their internals is fragile. Style them by
parameters (`Appearance`, `Color`), by `Class` on the host plus a rule in the theme stylesheet, and above
all by tokens; never by selectors into their shadow DOM. Tests select the host element by `data-testid`.
