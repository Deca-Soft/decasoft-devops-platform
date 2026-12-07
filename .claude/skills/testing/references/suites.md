### Where a test belongs

| Project under `tests/` | Holds | Runs in CI |
| --- | --- | --- |
| `Decasoft.DevOpsPlatform.UnitTests` | Domain rules and state transitions, Application services with hand-written fakes, mappers, validators, parsers, the authorizer, the template gate; no I/O, except blueprint tests that read the template files and reviewed snapshots in the repository, and `BicepRecompileTests`, which starts the pinned Bicep CLI | Yes; `BicepRecompileTests` is `LocalOnly`, gated by `DEVOPSAPP_BICEP_TESTS=1`, which PR CI sets after installing the pinned Bicep; the secret scanner's wall-clock `ScanCostTests` are `LocalOnly`, gated by `DEVOPSAPP_TIMING_TESTS=1`, which the nightly sets |
| `Decasoft.DevOpsPlatform.ArchitectureTests` | The rules in `docs/17-code-architecture.md` "Enforced by architecture tests": project references, no DTO in Persistence, no `Include` outside `GetForUpdate*`, lifetimes, what components may inject; reads `.csproj` files and sources, and reflects over the Application, Web.UI and Hosts.Web assemblies; no third-party library | Yes |
| `Decasoft.DevOpsPlatform.IntegrationTests` | Repositories, projections, migrations, unique indexes and concurrency against real SQL Server | `LocalOnly`: local `.\LOCALHOST`, and a SQL Server container (Testcontainers) in the nightly pipeline; never in PR CI |
| `Decasoft.DevOpsPlatform.AzureTests` | Adapters against the Azure test environment; one non-live check that the live-test container builds | Live tests `LocalOnly`; the container check runs in CI |
| `Decasoft.DevOpsPlatform.EndToEndTests` | Playwright in headless Chromium: sign-in through `tools/LocalOidc`, roles, sign-out across tabs, and per screen at 1280 and 390 px the layout, axe (WCAG 2.1 AA) and approved-image checks; in-memory data, no SQL, Azure or Claude | `LocalOnly`, gated by `DEVOPSAPP_E2E_TESTS=1`; runs locally and in the nightly pipeline (DOP-50); one guard test (every class opts in) runs in CI |

Later levels (bUnit components, Claude in Chrome charters) are described in
`docs/18-architecture-gaps.md` "Testing strategy"; Claude in Chrome charters are not .NET tests.

- Every projection gets an integration test proving it translates to SQL. Every architecture rule in 17
  gets an architecture test when the code it polices first exists.
- A test that needs a person, a real browser session or real credentials is **local-only**: it carries
  `[TestCategory("LocalOnly")]` and, on the class itself (condition attributes are not inherited),
  `[CICondition(ConditionMode.Exclude)]` (live Azure and Claude) or `[CIOptInCondition(<variable>)]` (SQL and
  E2E and the scanner's timing tests, which the nightly runs, and the Bicep recompile, which PR CI runs). In CI the condition skips it unless its variable is set; locally, a test that needs
  something the machine may lack reports itself inconclusive (`Assert.Inconclusive`, as in
  `AzureTests/LiveAzure.cs`), while the scanner's timing tests simply run.
- Seeds and fixtures use fake data only, dates relative to a fixed `FakeTimeProvider` instant, and a
  throwaway database per test class (ledger tables can't be cleaned with DELETE).
- Selectors in UI tests use the shared `TestIds` class, never text or CSS.
