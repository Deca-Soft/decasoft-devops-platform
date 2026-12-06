### Review checklist for a UI change

Walk it against the diff. Each line is a yes/no; a "no" is a finding with file and line (the
`review-findings` skill says how to write it).

#### Tokens and themes

- [ ] No hex, `rgb()`, named colour or raw px for colour, spacing, radius, shadow or type in `.razor`,
      `.razor.css` or inline `style` (`grep -nE '#[0-9a-fA-F]{3,8}\b|rgb\(' ` over the changed files).
- [ ] Each colour uses the alias token for its role (`tokens.md` table), not one that merely looks right.
- [ ] A new app token has a value in Dark, Dark DS **and** Light.
- [ ] Text on a brand fill uses `colorNeutralForegroundOnBrand`.
- [ ] Looked at in Dark and Dark DS at least (screenshots or the running app); Light renders without
      broken contrast.

#### Status and meaning

- [ ] Waiting states (awaiting approval, pending change, medium risk) use the warning badge with the red
      ⚠ icon, not a red badge.
- [ ] Red fill or red text appears only for failures, denials and high risk.
- [ ] No state is told by colour alone: a word, plus the icon where the rule asks for one.
- [ ] Planned features stay off unless their ticket is the change (DOP-55 age text, DOP-56 red nav count).

#### Components

- [ ] Each element uses the component in `component-map.md`; anything own-made says why in the PR.
- [ ] No v4 name or pattern (`FluentToolbar`, `FluentTextField`, `FluentDesignTheme`, `IToastService`,
      badge text as child content); no selector into a library component's shadow DOM.
- [ ] Grids are QuickGrid styled with tokens; no `FluentDataGrid` without a decision recorded in docs/17.
- [ ] Static SSR pages (AccessDenied, SignedOut, Error, NotFound) use only CSS and tokens, no component
      that needs interactivity, and do not render through the Fluent shell layout.
- [ ] Components inject nothing beyond docs/17's list (runner, `NavigationManager`, `ILogger<T>`, and the
      UI-only `IDialogService`, `INotificationService`, `IThemeService`); never a data or Azure service.
- [ ] One primary button per view or dialog; destructive or approving actions go through a confirmation
      dialog that names the object, with the footer labels set (not the default "OK").
- [ ] Sign-out is still a form POST with antiforgery.

#### Security (invariants 9 and 12)

- [ ] No `MarkupString`, `(MarkupString)` cast, or HTML-rendering parameter over text from Azure or users;
      Azure names, tags, errors and diffs render as plain text.
- [ ] No secret, token or setting value appears in a toast, message bar, tooltip or `title`.
- [ ] Buttons hidden for a role are also refused by the service: hiding is not authorization.

#### Accessibility

- [ ] Icon-only buttons have an accessible name; decorative icons are `aria-hidden`.
- [ ] Fields have visible, bound labels; validation messages sit next to the field and name the problem.
- [ ] Keyboard: Tab order, visible focus, Escape closes dialogs and the drawer, focus returns.
- [ ] Contrast holds in each theme for any new pairing (`accessibility.md` numbers).
- [ ] Motion respects `prefers-reduced-motion`.

#### Layout and states

- [ ] Works at 1280 and 390 px; nothing but the table container scrolls sideways; under 640 px the table
      becomes the card list and the phone action bar replaces the side decision card.
- [ ] Loading, empty, error and "no permission" states each render something deliberate.
- [ ] A capped list says so ("showing the first N"), as docs/17 "Grids and large reads" requires.
- [ ] Copy is sentence case, buttons are verbs, errors say what happened and what to do.

#### Tests

- [ ] Every new element a test needs carries a `data-testid` from `TestIds`, on the host element.
- [ ] New screens and states are in the E2E layout, axe and approved-image checks at both widths; the
      end-to-end suite ran (CLAUDE.md "Build and test"), and changed baselines were looked at before they
      were approved.
- [ ] No axe rule disabled or tag removed to get green.
