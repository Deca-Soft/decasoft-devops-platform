### Where a test belongs

| Project under `tests/` | Holds | Runs in CI |
| --- | --- | --- |
| `Decasoft.DevOpsPlatform.UnitTests` | Domain rules and state transitions, Application services with hand-written fakes, mappers, validators, parsers, the authorizer, the template gate; no I/O, except blueprint tests that read the template files and reviewed snapshots in the repository, and `BicepRecompileTests`, which starts the pinned Bicep CLI | Yes; `BicepRecompileTests` is `LocalOnly`, gated by `DEVOPSAPP_BICEP_TESTS=1`, which PR CI sets after installing the pinned Bicep; the secret scanner's wall-clock `ScanCostTests` are `LocalOnly`, gated by `DEVOPSAPP_TIMING_TESTS=1`, which the nightly sets |
| `Decasoft.DevOpsPlatform.ComponentTests` | bUnit: one page or component rendered alone, with Fluent's real services (the dialog provider where the test renders it), the other services its components inject, and a hand-written runner in place of the circuit's: each state it shows (loading, empty, error, no permission) and what a click or key press does. No host, layout or sign-in, so a cascading value the layout gives is passed by the test. Its `.csproj` references Web.UI and Application only | Yes |
| `Decasoft.DevOpsPlatform.WebTests` | The page or endpoint reached through the real Web host (`WebApplicationFactory`): `Program.cs`, sign-in, authorization policies, the circuit runner and the real Application services over in-memory repositories, logs, start-up checks | Yes |
| `Decasoft.DevOpsPlatform.ArchitectureTests` | The rules in `docs/17-code-architecture.md` "Enforced by architecture tests": project references, no DTO in Persistence, no `Include` outside `GetForUpdate*`, lifetimes, what components may inject; reads `.csproj` files and sources, and reflects over the Application, Web.UI and Hosts.Web assemblies; no third-party library | Yes |
| `Decasoft.DevOpsPlatform.IntegrationTests` | Repositories, projections, migrations, unique indexes and concurrency against real SQL Server | `LocalOnly`: local `.\LOCALHOST`, and a SQL Server container (Testcontainers) in the nightly pipeline; never in PR CI |
| `Decasoft.DevOpsPlatform.AzureTests` | Adapters against the Azure test environment; one non-live check that the live-test container builds | Live tests `LocalOnly`; the container check runs in CI |
| `Decasoft.DevOpsPlatform.EndToEndTests` | Playwright in headless Chromium: sign-in through `tools/LocalOidc`, roles, sign-out across tabs, and per screen at 1280 and 390 px the layout, axe (WCAG 2.1 AA) and approved-image checks; in-memory data, no SQL, Azure or Claude | `LocalOnly`, gated by `DEVOPSAPP_E2E_TESTS=1`; runs locally and in the nightly pipeline (DOP-50); one guard test (every class opts in) runs in CI |
| `Decasoft.DevOpsPlatform.FunctionalTests` | Playwright in headless Chromium on real SQL: the request flow walked by each role through `tools/LocalOidc`, and the role matrix (what each role is offered against `AuthorizationTable`, and whether it can finish it), with the host's Persistence registrations, a database per test class and fakes only at the Azure edges; a screenshot per step, not compared to images | `LocalOnly`, gated by `DEVOPSAPP_FUNCTIONAL_TESTS=1`; `.\LOCALHOST` locally, a SQL Server container in the nightly pipeline (DOP-156); one guard test (every class opts in) runs in CI |

Claude in Chrome charters are described in `docs/18-architecture-gaps.md` "Testing strategy"; they are
not .NET tests.

### A page's behaviour: component, WebTests or E2E

Put each claim in the cheapest suite that can break the way production breaks:

- **Component**: what the page shows for an answer of the runner, and what a click or key press on it
  does. Assert the outcome a person sees or the command that did or didn't run, not the options the page
  passed to Fluent. A key press reaches Fluent's handler only where the script call it asks first is set
  up (bUnit's Loose mode answers every call with its default: false, null, zero); prove such a test can
  fail with a sibling that expects the opposite outcome (Enter saves a dialog with fields).
  The fake runner answers each call by service and result type. It records every call with the values its
  operation captured, so a test can check which command ran and with which `ExpectedVersion`; it answers a
  cancelled token with `OperationCanceledException` without recording the call; and a call it had no
  answer for fails the test, because every test class inherits `ComponentTest`, whose cleanup checks it
  (`ComponentTestRulesTests` fails a class that doesn't). Two reads with the same service and result type
  (the rows count with and without hidden rows) get the same answer: the fake can't tell them apart.
- **WebTests**: the claim crosses the page: who may open it, what the real service saves or refuses,
  what is logged, how the host starts.
- **E2E**: only a browser can break it: Fluent's scripts, focus, layout widths, axe, images, two events
  reaching the server before it answers the first. A component test does not replace an E2E test of
  the same behaviour when the browser path is what failed.

- Every projection gets an integration test proving it translates to SQL. Every architecture rule in 17
  gets an architecture test when the code it polices first exists.
- A test that needs a person, a real browser session or real credentials is **local-only**: it carries
  `[TestCategory("LocalOnly")]` and, on the class itself (condition attributes are not inherited),
  `[CICondition(ConditionMode.Exclude)]` (live Azure and Claude) or `[CIOptInCondition(<variable>)]` (SQL,
  E2E and functional, and the scanner's timing tests, which the nightly runs, and the Bicep recompile, which PR CI runs). In CI the condition skips it unless its variable is set; locally, a test that needs
  something the machine may lack reports itself inconclusive (`Assert.Inconclusive`, as in
  `AzureTests/LiveAzure.cs`), while the scanner's timing tests simply run.
- Seeds and fixtures use fake data only, dates relative to a fixed `FakeTimeProvider` instant, and a
  throwaway database per test class (ledger tables can't be cleaned with DELETE).
- Selectors in UI tests, to find an element or to check that it is absent, are only these, in this order:
  - a `TestIds` value;
  - for an element without one (a row action, an overflow menu), its accessible name: `GetByRole` or
    `GetByLabel` in Playwright, its `aria-label` in bUnit;
  - for a Fluent dialog's footer buttons, which take no attribute, their exact text (in bUnit, among the
    `fluent-button` elements of the `fluent-dialog` around the dialog's TestId);
  - inside an element already found by one of these, a child tag or an exact text (the empty state's `h2`,
    the menu item "Rename" inside the menu found by its `aria-label`).

  Never a CSS class, and never a tag searched across the whole page.
