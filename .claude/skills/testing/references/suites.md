### Where a test belongs

| Project under `tests/` | Holds | Runs in CI |
| --- | --- | --- |
| `Decasoft.DevOpsPlatform.UnitTests` | Domain rules and state transitions, Application services with hand-written fakes, mappers, validators, parsers, the authorizer; no I/O | Yes |
| `Decasoft.DevOpsPlatform.ArchitectureTests` | The rules in `docs/17-code-architecture.md` "Enforced by architecture tests": project references, no DTO in Persistence, no `Include` outside `GetForUpdate*`, lifetimes; reads `.csproj` files and sources, no third-party library | Yes |
| `Decasoft.DevOpsPlatform.IntegrationTests` | Repositories, projections, migrations, unique indexes and concurrency against real SQL Server | Today `LocalOnly` (local `.\LOCALHOST`); planned on Testcontainers in CI |
| `Decasoft.DevOpsPlatform.AzureTests` | Adapters against the Azure test environment | `LocalOnly` |

Later levels (bUnit components, Playwright end to end, Claude in Chrome charters) are described in
`docs/18-architecture-gaps.md` "Testing strategy"; Claude in Chrome charters are not .NET tests.

- Every projection gets an integration test proving it translates to SQL. Every architecture rule in 17
  gets an architecture test when the code it polices first exists.
- A test that needs a person, a real browser session or real credentials is **local-only**: it carries
  `[TestCategory("LocalOnly")]` and, on the class itself (condition attributes are not inherited),
  `[CICondition(ConditionMode.Exclude)]`, and it is reported inconclusive (`Assert.Inconclusive`, as in
  `AzureTests/LiveAzure.cs`) unless its environment variable is set.
- Seeds and fixtures use fake data only, dates relative to a fixed `FakeTimeProvider` instant, and a
  throwaway database per test class (ledger tables can't be cleaned with DELETE).
- Selectors in UI tests use the shared `TestIds` class, never text or CSS.
