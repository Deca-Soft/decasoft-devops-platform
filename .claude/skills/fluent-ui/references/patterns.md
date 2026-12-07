### Patterns

Component names are v5; `component-map.md` has the full list and the v4 names to ignore in old examples.
Breakpoint: **640 px**, Fluent's boundary between the medium and large size classes
([layout](https://fluent2.microsoft.design/layout)). The E2E suite checks 1280 and 390 px.

#### App shell

- `FluentLayout`: a 48 px header on `colorNeutralBackground1`, the nav on the left, content on
  `colorNeutralBackground2` with `spacingHorizontalXL`/`XXL` padding (`M` on the phone). Set
  `MobileBreakdownWidth="640"`: the library's default switch is 768 px.
- Header, left to right: menu button (collapses the nav on desktop, opens the drawer on the phone),
  product name, environment badge, search (hidden under 640 px), profile menu. `FluentLayoutHamburger`
  shows only on mobile by default (`HamburgerDisplay.MobileOnly`); change its `Display` for the desktop
  collapse.
- Profile menu trigger: the name (13 px semibold) over the role (12 px Foreground3), then a 32 px round
  `FluentAvatar` with initials in the app's `--appAvatar*` tokens. Under 640 px the role hides; the name
  stays, because the layout tests require `TestIds.LayoutUserName` on the first screen.
- Profile menu (a native popover, see `component-map.md`): name, role, theme choice (Dark, Dark DS), Sign
  out. **Sign out is a real form POST with antiforgery** through a native `<button type="submit">` styled
  with tokens. `TestIds.LayoutUserName` is on the name in the trigger, `TestIds.SignOut` on the button.
- The environment badge shows only in the signed-in interactive shell, never on the plain shell.
- The layout is the only place that uses the `SignedIn` policy (docs/17 "Enforced by architecture tests").
- `<FluentProviders />` sits once, in the interactive shell layout; never per page. One
  `FluentMessageBarProvider Section="page"` sits at the top of the shell's content area (`FluentProviders`
  does not include it); a page that wants service bars under its command bar adds its own section there.
- `MainLayout` branches on render mode: statically rendered pages get the plain shell; see "Static SSR
  pages" below.
- After navigation, focus moves to the page's `<h1>`: keep the `FocusOnNavigate` already in `Routes.razor`
  so screen readers announce the new page
  ([focus on navigation](https://learn.microsoft.com/aspnet/core/blazor/fundamentals/routing?view=aspnetcore-10.0#focus-an-element-on-navigation)).

#### Nav

- Sections (Operate, Change, Govern) with a small caption, items with a 20 px regular icon and a label.
- Selected item: `colorSubtleBackgroundSelected`, semibold text, a 3 px pill in `colorCompoundBrandStroke`
  on the left, filled icon in `colorBrandForeground2`. `aria-current="page"` on the link.
- Collapsed on desktop: icons only, the label as tooltip and accessible name. Under 640 px: a drawer over
  a `colorBackgroundOverlay` scrim, `shadow28`, closing on Escape, scrim click and navigation.
- Counts on nav items are neutral (informative) badges. A red count is DOP-56, not default.
- Items the user's role cannot use are hidden, and the service refuses them anyway.

#### Page header and command bar

- Breadcrumb (caption, `colorNeutralForeground3`, 4 px above the title) when the page is below another,
  and on Inventory ("Home › Inventory", Sebs's mockup, DOP-71); one `<h1>` in `fontSizeBase600` (`500` on
  the phone) on one line with its status badge, both centred; a one-line subtitle in Foreground3.
- Actions on the page go in a command bar under the header. v5 has no `FluentToolbar`: a horizontal
  `FluentStack` of subtle buttons with icon and text, `FluentDivider` between groups, one primary at most,
  secondary actions pushed to the end, on `colorNeutralBackground1` with `shadow2`.
- Disabled actions say why in a tooltip ("You need the Approver role") on a `DisabledFocusable` button;
  a tooltip never carries the only copy of essential information.

#### Message bars, toasts, dialogs

| Need | Use | Rules |
| --- | --- | --- |
| A state of the page that stays true (last scan failed, scan in progress, read-only role) | `FluentMessageBar` under the command bar | Intent success, warning, error or info; stack Error > Warning > Success > Info; errors and warnings carry an action or link; a dismissed error comes back while it is still true |
| Feedback for an action that needs nothing more (scan requested, comment saved) | Toast through `INotificationService` | Past-tense title, body under 60 characters, times out after 7 s when it has no action, bottom-right, at most 4 |
| A decision that changes or destroys something (approve, reject, delete) | Dialog through `IDialogService` | Title states the action and object; body leads with the consequence; buttons repeat the verb ("Approve change" / "Cancel"), so set `Footer.PrimaryAction.Label` (the default is a localized "OK"); primary on the action, focus returns to the trigger; never nested |
| Waiting for approval on a screen | Warning message bar with the red ⚠ icon and the action ("Review") | Same red-icon rule as the badge (`tokens.md`) |

Never put a failure only in a toast: it disappears. Fluent ([message bar](https://fluent2.microsoft.design/components/web/react/core/messagebar/usage),
[toast](https://fluent2.microsoft.design/components/web/react/core/toast/usage),
[dialog](https://fluent2.microsoft.design/components/web/react/core/dialog/usage)).

Approve and reject: the dialog names the request and its bundle, says the approval binds to what was
shown, and offers a comment field when rejecting. The requester never sees the Approve button, and the
service refuses them anyway (requester ≠ approver, invariant 12).

#### Forms and validation

- Plain `EditForm` (v5 removed `FluentEditForm`) with the library's inputs and their `Label` and
  `Message` parameters, or `FluentField` (label, hint, validation message). Labels
  above the field, always visible; hints say the format ("Microsoft.Web/sites").
- Validate on submit and show every field error at once, next to its field, plus a summary message bar
  for errors that belong to no field. Server-side validator errors (docs/17, no FluentValidation) map to
  the same fields.
- Inputs keep the `maxlength` the service enforces.
- Filters apply on Enter or the Apply button (or after a debounce, docs/17 "Grids"); active filters show
  as dismissible tags under the bar; "Clear" resets them.
- A filter row is a flex row aligned to the end: labels above 32 px inputs, then Apply (primary) and Clear
  (default), 32 px. `FluentTextInput`'s `fluent-field` brings a vertical margin (`my-3-o`) and a 2 px gap
  before its empty message row; both must go (`margin: 0; row-gap: 0`, the label's own 4 px margin), or
  the inputs end above the buttons. `LayoutTests` checks the line. Under 640 px: two columns, the first
  field and the buttons full width.
- Submit buttons show a busy state and are disabled while the operation runs, so a double click does not
  send twice (the loading flag in the `dotnet` skill).

#### Loading, empty, error, no permission

| State | Render | Not |
| --- | --- | --- |
| First load, structure known (grid, cards) | Skeleton rows in the real layout, `aria-busy="true"` on the region | A spinner over a blank page |
| Action under 1 s | Nothing; the button's busy state | |
| Action over 1 s | Spinner next to the action, a label after 3 s ("Scanning…") | Blocking the whole page |
| Empty list, no filter | Icon, title ("No resources yet"), one sentence, the next action ("Scan now") if the role allows | A blank table |
| Empty list with filter | "No resources match these filters" and a "Clear filters" button | |
| Error | Error message bar with what to do; the grid returns an empty result (docs/17: an exception escaping the provider kills the circuit) | A raw exception text |
| No permission | The shared `AccessMessage` component | A disabled page full of controls |
| Capped list | "Showing the first N" | Silently missing rows |

#### Badges

- Status badges: tint appearance, the status colour, 1 or 2 words, sentence case, an icon only where the
  rule asks (the ⚠ on attention states). One size per screen.
- Environment badge: yellow from the app's `--appEnvBadge*` tokens (status badges never use yellow), on the
  header, never removable.
- Counts on tabs: informative. An icon-only badge has an `aria-label`.

#### Tables and the card list under 640 px

- QuickGrid stays (docs/17). Wrap it in an element of the page and style it from the page's `.razor.css`
  with `::deep` (scoped CSS reaches a child component only through a wrapping element), `Class` on the
  table and `RowClass` for per-row state such as the attention stripe
  ([QuickGrid row styles](https://learn.microsoft.com/aspnet/core/blazor/components/quickgrid?view=aspnetcore-10.0#apply-row-styles),
  [CSS isolation](https://learn.microsoft.com/aspnet/core/blazor/components/css-isolation?view=aspnetcore-10.0#child-component-support)).
  .NET 11's QuickGrid renders sort and pager controls as links instead of buttons, so selectors list both
  forms when the app moves to .NET 11
  ([breaking change](https://learn.microsoft.com/aspnet/core/breaking-changes/11/quickgrid-controls-render-as-links)).
  Look: header 44 px semibold on Foreground1, row lines `colorNeutralStroke3`, row hover
  `colorSubtleBackgroundHover`, the table inside a card (`colorNeutralBackground1`, `shadow4`,
  `borderRadiusXLarge`), the paginator in the card's footer. Cells are 44 px with padding 0 12 px; QuickGrid's
  own cell rule outranks a plain `::deep td`, so the selector goes through the table's class. The paginator
  draws its own top line and margin, which the page removes. The name cell leads with the resource-type
  chip (`tokens.md`), and the Type column shows the friendly name with the raw type in `title`.
- A column is sortable only when the server sorts by what the column shows. Type shows a friendly name
  while the server would order by the raw ARM type, so it is not sortable. The Type filter lists the types
  the inventory holds (a distinct, capped read through `InventoryQueries.ListTypesAsync`), each by its
  friendly name from the Domain catalog or, for a type the catalog doesn't know, its last segment followed
  by its provider and parents ("Images (microsoft.compute/galleries)"); grouped under category headings (`optgroup`); hidden types only while "Show hidden types" is
  ticked. It sends the raw type, which the filter matches exactly.
- Every row has the same height when virtualized (docs/17). A cell with `nowrap` in an auto-layout table
  grows to fit its text, so a long Azure name truncates only under a cap (`--appNameCellMaxWidth` on the
  name cell's content), ends in an ellipsis and keeps the full text in `title`. The phone card shows the
  name in full, wrapping it. `ShellTests` checks both with a seeded long name.
- The row's main link is a real `<a>`; the row itself is not clickable.
- Under 640 px the table is hidden and the same rows render as a card list: name and status on the first
  line, type, group and location in caption text below. Same data, same order, same paging; keep
  `TestIds` on both, or the tests pick the visible one.
- Sort indicators on sortable headers only; `aria-sort` on the sorted column.

#### Phone action bar

On screens with a decision (approval), under 640 px the side decision card is replaced by a bar fixed
to the bottom: `colorNeutralBackground1`, `shadow16`, the primary and secondary buttons side by side,
at least 44 px tall, with safe-area padding (`env(safe-area-inset-bottom)`). The page gets bottom padding
so the bar never covers the last content. Same buttons, same dialogs as desktop.

#### Own components

The diff viewer, the what-if list and the risk meter are own components built from tokens
(`fontFamilyMonospace`, the diff tokens, status foregrounds). They render Azure text as text: Razor
escapes `@value`, so build lines from strings, never from HTML. Long lines wrap with
`overflow-wrap: anywhere` inside the panel, never widen the page.

#### Static SSR pages

AccessDenied, SignedOut, Error and NotFound render without a circuit, through the static branch of
`MainLayout` (no `FluentLayout`, nav, profile menu, environment badge or `FluentProviders`). NotFound also
renders inside the Fluent shell when the interactive router shows it after a client-side navigation. Inside: the same theme stylesheet and theme attributes, plain HTML with
token classes (a card, a title, a link back), and no library component that needs interactivity. The
plain layout scrolls on a phone despite the library's `body { overflow: hidden }`.
