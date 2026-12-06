### Accessibility

The target is WCAG 2.1 AA, checked by axe in the end-to-end suite on every screen at desktop and phone
width (`tests/Decasoft.DevOpsPlatform.EndToEndTests/AccessibilityTests.cs`). Fluent UI Blazor components
come accessible; the app's own markup, colours and wording are where defects come from.

#### Contrast (in every offered theme, and in Light)

| What | Minimum | WCAG |
| --- | --- | --- |
| Body text, captions, badge text, link text | 4.5:1 | [1.4.3](https://www.w3.org/WAI/WCAG21/Understanding/contrast-minimum.html) |
| Text 18.66 px bold / 24 px regular and larger (Fluent rounds to 18.5 px) | 3:1 | 1.4.3 |
| Icons that carry meaning, a control's boundary, focus indicator, status dots, chart marks | 3:1 against what is next to them | [1.4.11](https://www.w3.org/WAI/WCAG21/Understanding/non-text-contrast.html) |
| Disabled controls, decorative dividers, logos | none | 1.4.3 exceptions |

- Measure against the real background: a warning icon inside a warning badge is measured against the
  badge fill, not the page. That is why `--attnIcon` is lighter in the dark themes (`tokens.md`).
- Dark DS puts dark ink on the sand brand fill; text on brand always uses `colorNeutralForegroundOnBrand`.
- Text over a gradient or an image is a contrast axe cannot decide; the suite fails on it on purpose.
  Use a flat token background instead.

#### Focus and keyboard

- Every interactive element is reachable with Tab in reading order and shows a visible focus ring:
  `:focus-visible` with a 2 px outline in `colorStrokeFocus2`. Never `outline: none` without a replacement.
- Use real elements: `<button>` for actions, `<a href>` for navigation. A clickable `<div>` or `<tr>` is a
  defect; put a link or button inside the row instead.
- Dialogs trap focus, close on Escape, and return focus to the button that opened them. Fluent UI Blazor's
  dialog does this; a hand-made overlay must do it too, so do not hand-make one.
- The phone nav drawer: focus moves into it when it opens, Escape closes it, and the scrim closes it.
- Skip link to `main` in the shell; one `<h1>` per page; headings in order.
- Arrow-key behaviour inside composite widgets (tabs, menus, grids, toolbars) comes from the Fluent
  component; do not reimplement it.

#### Names and roles

- Every icon-only button has an accessible name (`aria-label` or `Title`, depending on the component):
  the menu button, close on a toast, the pager arrows.
- Icons next to text are `aria-hidden="true"`; the text carries the meaning.
- Each form field has a visible label bound to it (`FluentField`'s label or `<label for>`). A placeholder
  is not a label.
- Status changes that appear without navigation (a scan started, a save failed) are announced: a toast
  or message bar with `role="status"` (polite) or `role="alert"` (errors that block). The library sets
  these on its own components; check own markup.
- Lists that become cards on the phone keep list semantics (`role="list"`/`listitem`, or `<ul>`), and the
  table keeps a caption or `aria-label`.

#### Motion

Drawers, collapses and spinners respect `prefers-reduced-motion: reduce`: transitions off, the spinner
replaced by a static indicator plus text. Nothing flashes more than three times a second.

#### Zoom and reflow

The layout works at 320 CSS px wide (400 % zoom) and at 200 % text zoom without clipping or horizontal
scrolling of the page ([1.4.10](https://www.w3.org/WAI/WCAG21/Understanding/reflow.html),
[Fluent accessibility](https://fluent2.microsoft.design/accessibility)). Touch targets on the phone are
at least 44 × 44 px (Fluent's web guidance), which includes the phone action bar's buttons. Only the data table may scroll
horizontally inside its own container, and below 640 px it becomes a card list instead.

#### axe in the end-to-end suite

- A new screen gets rows in `AccessibilityTests` at both widths, and its states (empty, error, dialog
  open) where they render different markup.
- Shadow DOM: axe-core walks open shadow roots, but a selector in a test must target the host element's
  `data-testid`, never the library's internal parts.
- An axe finding is fixed, never excluded. Turning a rule off or narrowing the tags in `ScreenChecks`
  to make a screen pass is a finding in review.
- A clean axe run is not a clean screen. Keyboard order, focus return and the screen-reader text of
  dynamic updates need a manual pass (the Claude in Chrome charter in `docs/18-architecture-gaps.md`).
