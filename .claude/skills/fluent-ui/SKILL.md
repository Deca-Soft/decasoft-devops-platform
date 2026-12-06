---
name: fluent-ui
description: >-
  Fluent 2 craft for DevopsApp screens with Fluent UI Blazor 5: picking the component for a screen
  element or building an own one from tokens, colour and status through alias tokens only, the Dark,
  Dark DS and Light themes, the "needs attention" red-icon rule, app shell, nav, command bar, message
  bars, dialogs, forms, empty/loading/error states, the card list and action bar under 640 px,
  accessibility (contrast, focus, keyboard, axe), UI copy, and reviewing a UI change.
when_to_use: >-
  Writing, styling or reviewing a Razor page, component, layout or stylesheet in Web.UI or the Web host,
  or designing a new screen.
paths:
  - "**/*.razor"
  - "**/*.razor.css"
  - "**/wwwroot/**/*.css"
---

The decision is in `docs/17-code-architecture.md` "UI component library": Fluent 2
([fluent2.microsoft.design](https://fluent2.microsoft.design/)) through Fluent UI Blazor 5.1
(`Microsoft.FluentUI.AspNetCore.Components`). Security rules for components are invariants 9 and 12 in
`CLAUDE.md`; component authoring, forms and render modes in general are the `dotnet-blazor` plugin
skills. This skill is how a screen looks and behaves the Fluent way. When the library's docs and this
skill disagree on an API, the installed package wins: check it and fix this skill.

### Decided (do not reopen)

The themes, the red-icon rule, QuickGrid, the static SSR pages, which Fluent services a component may
inject, `data-testid` on hosts and the planned DOP-55 and DOP-56 are decided in `docs/17-code-architecture.md`
"UI component library". Read it there; this skill applies it. E2E visual baselines are re-approved when
the shell lands.

Component injection is wider than the architecture test enforces today: the UI-only Fluent services
(`IDialogService`, `INotificationService`, `IThemeService`) and what Fluent base classes need
(`IFluentLocalizer`, a `LibraryConfiguration` constructor parameter) are allowed by that decision, and the
app-shell ticket widens `ComponentInjectionTests` to match. Before that ticket lands, a component that
needs one of them fails the test: that is the ticket's work, not a reason to weaken the test elsewhere.

### Why Fluent 2

The IT team lives in the Azure portal, Entra and Microsoft 365. Fluent 2 gives the same header, nav,
command bar, message bars, badges and dialogs, so the app reads as one of those tools and nobody learns a
new visual language. Fluent UI Blazor ships it as Blazor components, so screens stay C#. Everything is
built on tokens: one set of names, three sets of values.

### The four rules that catch most defects

1. **Library component first.** Look the element up in `references/component-map.md`. Build an own
   component only where the map says so (diff, what-if list, phone card list, action bar), and build it
   from tokens.
2. **Tokens only.** No hex, `rgb()` or raw px in a component or its `.razor.css`; use the alias token for
   the role. See `references/tokens.md`.
3. **Colour means one thing.** Green done, warning-with-red-icon waiting, red failed or denied, neutral
   information. Never colour alone: always a word too.
4. **Every state is designed.** Loading, empty, error, no permission, capped list, phone width. See
   `references/patterns.md`.

```razor
@* Good: library component, token-styled own class, untrusted text as plain text *@
<FluentMessageBar Intent="MessageBarIntent.Error" data-testid="@TestIds.InventoryError">
    Last scan of @failedGroup failed. @azureError
</FluentMessageBar>

@* Bad: hand-made bar, raw colour, Azure text rendered as HTML *@
<div style="background:#3b0509;color:#dc626d">@((MarkupString)azureError)</div>
```

### Writing for the UI

Fluent's voice: clear, concise, helpful ([content design](https://fluent2.microsoft.design/content-design)).

- Sentence case everywhere, no all caps (the environment badge is the one styled exception): "Scan now",
  "Awaiting approval", not "Scan Now". No full stop in titles, buttons or labels.
- Address the reader as "you"; present tense, active voice; no exclamation marks.
- Buttons are verbs naming the result: "Approve change", "Reject request", "Scan now"; not "OK", "Yes",
  "Submit". A confirmation dialog's buttons answer its title. "Cancel" discards what the user started;
  "Close" leaves it as it was. Never "OK" to dismiss an error.
- Dialog and message titles state the point ("Your session ended", not "Error"); the body leads with the
  consequence.
- Errors say what happened and what to do next, without blame and without internals: "The scan of
  rg-test failed. Try again in a few minutes." Never a stack trace, exception type, secret or setting value.
- Success messages state what changed, without "successfully": "Scan requested", "Change approved".
- Links describe their target; never "click here", never "above" or "below".
- Numbers and times are concrete: "3 resources removed", "Last scan 10 min ago".
- One word per concept (request, change, approval) across screens.

### References

| File | Read when |
| --- | --- |
| `references/component-map.md` | Choosing what renders an element; v4 names found in examples |
| `references/tokens.md` | Any colour, spacing, radius, shadow, type or theme work; status colours |
| `references/patterns.md` | Building a screen: shell, nav, command bar, messages, dialogs, forms, states, tables, phone |
| `references/accessibility.md` | Contrast, focus, keyboard, labels, motion, axe |
| `references/checklist.md` | Reviewing a UI change, or before saying one is done |

### When not to use this skill

Data loading, paging and the per-operation runner behind a grid are docs/17 "Grids and large reads" and
the `dotnet` skill. Test structure is the `testing` skill. Mockups and the prototype are reference only:
`prototype/` and `docs/mockups/` are never edited.
