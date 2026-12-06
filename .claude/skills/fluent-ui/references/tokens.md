### Tokens

Fluent 2 has two layers: **global tokens** (raw values: `colorPaletteRed...`, the grey and brand ramps)
and **alias tokens** that name a role (`colorNeutralBackground1`, `colorStatusDangerForeground1`). A
component uses the alias for its role, so one theme swap restyles everything
([design tokens](https://fluent2.microsoft.design/design-tokens)). Fluent UI Blazor 5 exposes them as CSS
custom properties with the same names: `var(--colorNeutralBackground1)`.

**Never a raw hex, `rgb()` or pixel size in a component or its `.razor.css`.** The only hex values in the
app are the theme blocks below. A value no token covers becomes a new app token in the theme blocks, with
a value for every theme, never a literal in the component.

```css
/* Good */
.scan-line { color: var(--colorNeutralForeground3); gap: var(--spacingHorizontalS); }
/* Bad: breaks in Dark DS and Light, and nobody can find it later */
.scan-line { color: #adadad; gap: 8px; }
```

#### Which family for what

| Role | Tokens | Notes |
| --- | --- | --- |
| Page background | `colorNeutralBackground2` | The shell's content area |
| Surfaces (cards, header, dialogs, menus) | `colorNeutralBackground1` | Raised on top of Background2 |
| Nav pane, sunken areas, code headers | `colorNeutralBackground3`/`4` | Darker than the page in dark themes |
| Hover, pressed, selected on surfaces | `colorNeutralBackground1Hover`/`Pressed`/`Selected` | Never compute with `color-mix` |
| Hover on transparent things (nav items, icon buttons, rows) | `colorSubtleBackgroundHover`/`Pressed`/`Selected` | |
| Text | `colorNeutralForeground1` body and titles; `2` secondary; `3` captions, metadata; `4` line numbers only | Foreground4 is too faint for anything a user must read |
| Disabled | `colorNeutralForegroundDisabled`, `colorNeutralBackground3` | Disabled text is exempt from contrast rules, so never put information only in disabled text |
| Borders | `colorNeutralStroke1` controls; `2` cards, dividers; `3` row lines; `colorNeutralStrokeAccessible` an input's bottom line | Stroke2/3 are decorative (below 3:1); a control's boundary uses Stroke1 or Accessible |
| Brand | `colorBrandBackground` (+Hover/Pressed) primary fills; `colorBrandForeground1`/`2` brand text and selected icons; `colorBrandForegroundLink`; `colorCompoundBrandStroke` selected indicator, focus underline | Text on a brand fill is `colorNeutralForegroundOnBrand`, never `#fff` (Dark DS puts dark ink on sand) |
| Focus | `colorStrokeFocus2` outer, `colorStrokeFocus1` inner | 2 px outline on `:focus-visible` |
| Information (no `colorStatusInfo` family exists) | Neutral tokens (`colorNeutralBackground3`, `colorNeutralForeground3`) or brand | Fluent has status tokens only for success, warning, danger |
| Status | `colorStatus{Success,Warning,Danger}{Background1,Foreground1,Border1}`, `Foreground3` for warning badge text | See "Status colours" |
| Environment badge (TEST, PROD) | App tokens `--appEnvBadgeBackground`/`Foreground`/`Border` | Not a status: it labels where you are. The mockup's yellow (#463100 / #feee66 / #817400 in both dark themes) is not the library's `colorPaletteYellow*`, so the app keeps its own tokens |
| Overlay behind dialogs and the phone drawer | `colorBackgroundOverlay` | |
| Spacing | `spacingHorizontal*`, `spacingVertical*` (XXS 2, XS 4, SNudge 6, S 8, MNudge 10, M 12, L 16, XL 20, XXL 24, XXXL 32 px) | 4 px grid |
| Radius | `borderRadiusMedium` (4) buttons, inputs, menu items; `borderRadiusXLarge` (8) cards, dialogs, menus; `borderRadiusCircular` pills, avatars; none on nav and tab bars | Token `borderRadiusLarge` is 6 px, while the site's "Large" shape is 8 px: use the token by name, never the site's px |
| Stroke width | `strokeWidthThin` (1) borders; `strokeWidthThick` (2) focus, input underline; `strokeWidthThicker` (3) selected tab and nav indicator | |
| Elevation | `shadow2` command bar, edgeless cards; `shadow4` cards; `shadow8` toasts, raised bars; `shadow16` menus, callouts, phone action bar; `shadow28` nav drawer, bottom sheets; `shadow64` dialogs | Higher shadow = more temporary and more on top ([elevation](https://fluent2.microsoft.design/elevation)); one light direction |
| Type | `fontFamilyBase` (the app sets the prototype's list, which starts with "Segoe UI Variable Text", in every theme), `fontFamilyMonospace`; `fontSizeBase200`/`lineHeightBase200` caption, `300` body, `400` card titles, `500` dialog titles and phone page titles, `600` page titles; `fontWeightSemibold` for emphasis | Pair each size with its line height |
| Motion | `durationNormal` (200 ms) with `curveDecelerateMid` for drawers and collapses | Off under `prefers-reduced-motion` |

#### The themes

| Theme | Offered | Neutrals | Brand | Text on brand |
| --- | --- | --- | --- | --- |
| Dark (default) | Yes | Fluent `webDarkTheme` greys | Fluent web blue (`colorBrandBackground` #115ea3) | White |
| Dark DS | Yes | Warm graphite (Background1 #211f1c) | Sand #e8d2a6 | Dark ink (`colorNeutralForegroundOnBrand` #181613) |
| Light | No, built and kept working | Fluent `webLightTheme` | Fluent web blue | White |

How v5 themes ([themes](https://github.com/microsoft/fluentui-blazor/blob/dev/examples/Demo/FluentUI.Demo.Client/Documentation/General/Theme/Themes.md),
[styles](https://github.com/microsoft/fluentui-blazor/blob/dev/examples/Demo/FluentUI.Demo.Client/Documentation/General/Styles.md)):
`FluentDesignTheme` is gone; the library writes the tokens as CSS variables. It takes mode and brand from
`data-theme` (`dark`, `light`, `system`) and `data-theme-color` on `<body>` once, at start-up; after that
from `IThemeService` calls and, when no `mode` is stored, from the operating system's light/dark setting. A single brand colour generates the 16-step brand ramp.

Checked in the source at the `v5.1.0` tag
([Theme.ts](https://github.com/microsoft/fluentui-blazor/blob/v5.1.0/src/Core.Scripts/src/Utilities/Theme.ts),
[ThemeService.cs](https://github.com/microsoft/fluentui-blazor/blob/v5.1.0/src/Core/Components/Theme/Services/ThemeService.cs)):

- `initializeThemeSettings` runs in the library's Blazor JS initializer (`beforeStart`), so it runs when
  `blazor.web.js` starts, after the `<body>` markup above that script has been parsed.
- It resolves the mode as: the `mode` field of the library's `localStorage` entry
  `fluentui-blazor:theme-settings`, else `<body data-theme>`, else the system setting. The stored entry
  wins over the attribute. (The library's own ReadMe calls the field `theme`; the code reads `mode`.)
- It reads `<body data-theme>` only then; nothing watches the attribute afterwards, so changing it later
  does not change the library's tokens.
- It also listens to the operating system's light/dark setting (`addSystemThemeChangeListener`, also in
  `beforeStart`): unless the stored `mode` is `dark` or `light`, a change there re-applies the system mode
  and ignores `<body data-theme>`.
- After applying a mode it sets `<body data-theme="dark">` in dark and removes the attribute in light.
- `SetThemeAsync(ThemeMode)`, `SetThemeAsync(ThemeColorVariant.Default, ThemeMode)` and
  `SetThemeAsync(ThemeColorVariant)` write the stored entry; so do `SetThemeAsync(ThemeSettings)` and
  `SetThemeAsync(string color, ...)` (base `brand`). `SetThemeAsync(Theme)` and `SetThemeToElementAsync`
  apply tokens without writing it.

How the app uses it:

- Dark and Light are library modes with the Fluent brand. **Dark DS** is the library's dark mode plus
  the app's own block that overrides the neutral, brand and status tokens with the Decasoft values
  (graphite and sand; a generated brand ramp alone cannot give warm neutrals or dark ink on brand).
- **Dark** overrides only the status tokens, with the mockup's values (Sebs, DOP-71): the library's dark
  warning is a lighter orange (#4a1e04 / #f98845 / #f7630c). Warning #411200 background, #faa06b text
  (`Foreground1` and `Foreground3`), #da3b01 border; success #052505 / #54b054 / #107c10; danger #3b0509 /
  #dc626d / #d13438. `ShellTests.TheWarningBadgeTakesTheMockupsWarningTokensAndTheEnvironmentBadgeKeepsItsYellow`
  checks the warning values in Dark and Dark DS. Light keeps the library's values.
- The approved values are in the Fluent copy of the prototype's `styles.css` (the mockup's source); copy
  them, never retype them.
- Every token the app defines has a value for Dark, Dark DS **and** Light: a gap in Light is a defect
  even though Light is not offered, because it is kept working.

Mapping the app's three themes onto the library's attributes (the prototype's single
`<html data-theme="dark|light|dark-ds">` does not carry over as is: the library reads `data-theme` on
`<body>` and only knows `light`, `dark`, `system`):

| App theme | `<body data-theme>` (library) | App attribute on `<html>` | Override block |
| --- | --- | --- | --- |
| Dark | `dark` | `data-app-theme="dark"` | `[data-app-theme="dark"]` status tokens; `--fontFamilyBase` (every theme, `html[data-app-theme]`) |
| Dark DS | `dark` | `data-app-theme="dark-ds"` | `[data-app-theme="dark-ds"]` neutrals, brand, status; `--fontFamilyBase` |
| Light | `light` | `data-app-theme="light"` | Library colours; only `--fontFamilyBase` |

- The app keeps its own `localStorage` key (`dark`, `dark-ds`, `light`; missing means `dark`).
- An inline script in `<head>` reads that key and sets `<html data-app-theme>` before first paint, so the
  Dark DS block applies from the first frame. The same script makes the library's stored entry agree
  with the app's choice: it **always** writes `mode` in `fluentui-blazor:theme-settings` (creating the entry
  if missing) as the library mode of the app theme (`dark` for Dark and Dark DS). The stored `mode` beats
  the body attribute at start-up and is the only thing that stops the OS listener from switching a Dark
  user to light tokens mid-session.
- An inline script as the **first child of `<body>`**, before `blazor.web.js`, sets `<body data-theme>`
  from the same key. A `<head>` script cannot do it: `<body>` does not exist yet. While only Dark and Dark
  DS are offered, static `<body data-theme="dark">` in `App.razor` does the same.
- Switching between Dark and Dark DS at run time only changes `data-app-theme` and the app's key: both
  are library dark, so the library needs no call.
- Light is not offered now. If it is, switching to or from Light either writes the app's key and
  reloads the page, or calls `IThemeService.SetThemeAsync(ThemeMode.Light)` (or `ThemeMode.Dark`), which
  applies the library's web tokens and writes the library's stored `mode`, so the app's key must be
  written in the same step. Never `SetThemeAsync(ThemeSettings)` or the colour overload: they store base
  `brand`.
- Checked when the shell landed (DOP-64): the library's tokens appear only when its initializer runs, so
  before that Dark falls back to the dark canvas (`color-scheme: dark` on `<html>`), while Dark DS is right
  from the first frame (`ThemeTests` records every frame). Still unverified: whether an enhanced navigation
  between static pages resets the attributes on `<html>` and `<body>`; App.razor re-applies them on
  `enhancedload`, and no test covers it.
- The theme script also re-applies on the `storage` event, so a choice made in one tab reaches the others,
  and keeps the radios in step with the `data-app-theme` the page shows.
- The app's blocks, plus app tokens such as `--attnIcon` and the diff colours, live in one theme
  stylesheet in the Web host's `wwwroot`, loaded after the library's; the override selector must win
  over the values the library writes at run time (check specificity and order in the browser).
- Static SSR pages get the same attributes and stylesheet, so they follow the choice with no component.

#### Status colours

| Meaning | Colour | Examples |
| --- | --- | --- |
| Done, healthy, allowed | Success (green) | Scan succeeded, approved, applied |
| Needs attention | Warning (yellow/orange) badge **with a red ⚠ icon** | Awaiting approval, pending change, medium risk |
| Failed, denied, high risk | Danger (red) | Scan failed, rejected, denied, high risk, policy violation |
| Neutral information | Informative (neutral grey) | Counts on tabs, "not scanned yet", type labels |
| Where you are | Yellow, environment badge only (`--appEnvBadge*`) | TEST, PROD |

The library's tint badges take the yellow palette for `BadgeColor.Warning` and draw no border. A global rule
in `theme.css` gives every tint badge the mockup's shape (20 px, 1 px border, 12/16 semibold, 4 px gap);
its colours apply only to the ones the mockup defines: the status tokens for `warning`, `success` and
`danger`, and `colorNeutralBackground4`, `colorNeutralForeground3`, `colorNeutralStroke2` for `informative` and
for a badge with no `Color`. Any other `BadgeColor` keeps the library's background, text and border colour; the shared rule sets only the border's width and style. Warning, success and error
message bars take the same status background and border. The library's `colorPaletteYellow*` tokens are not
overridden in any theme.

**The red-icon rule (Sebs, decided).** A "needs attention" state is the normal warning badge; only its ⚠
icon is red, through the app token `--attnIcon`: #d13438 in Light, #dc626d in Dark and Dark DS (#d13438
inside the dark warning badge measured 2.7:1, below the 3:1 for non-text). Full-red badges for these
states were rejected. Red as a fill or as text is reserved for failures, denials and high risk, so red
keeps meaning "something went wrong".

```razor
@* Good: warning badge, red icon via the app class (v5: the text goes in Content) *@
<FluentBadge Appearance="BadgeAppearance.Tint" Color="BadgeColor.Warning" Class="attn"
             IconStart="@(new Icons.Regular.Size12.Warning())" Content="Awaiting approval" />

@* Bad: red badge for a state that is waiting, not failing *@
<FluentBadge Appearance="BadgeAppearance.Tint" Color="BadgeColor.Danger" Content="Awaiting approval" />
```

```css
/* Theme stylesheet, once. FluentIcon writes its fill as an inline style, which beats any selector;
   !important is the only stylesheet rule that wins over it. */
.attn svg { fill: var(--attnIcon) !important; }
```

`FluentBadge` renders its icon through `FluentIcon` with an inline `fill`, so a plain rule loses: this is
the one place the app needs `!important`, and the comment above says why. The selector was confirmed on the
first attention badge (Inventory's "Not configured", DOP-64): the icon is in the light DOM, and
`ShellTests.TheNeedsAttentionBadgeKeepsTheWarningColourAndPaintsOnlyItsIconRed` checks its computed fill in
Dark, Dark DS and Light. Warning message bars for waiting states (a missed scan) carry the same `attn`
class. Badges use `Icons.Regular.Size12.Warning` (the mockup's 12 px badge icon); `Size16.Warning` exists too.

Colour is never the only signal: every status badge carries a word, and the attention state also carries
the ⚠ icon (WCAG 1.4.1).

#### Diff and code colours

The diff view uses app tokens `--colorDiffAdd` and `--colorDiffDel` for line backgrounds and the status
foregrounds for the `+`/`−` signs. The sign is always printed: colour alone does not tell an added line
from a removed one.

#### Resource-type tiles

Small tiles that mark an Azure resource type (web app, function, Key Vault) carry a text label and are
decorative colour; their colours are app tokens per type (`--appType{Web,Plan,KeyVault,Storage}{Background,Foreground}`)
in `theme.css`'s `:root`, the same in every theme, not hex in the component. Types the map does not
know use `colorNeutralBackground5` and `colorNeutralForeground2`. Letter, tone and friendly name come
from `ResourceTypeLooks.Of` in Web.UI (unit-tested); the chip is `aria-hidden`, because the type is
written out beside it.
