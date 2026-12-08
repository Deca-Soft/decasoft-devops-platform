# Functional browser tests on SQL

Playwright for .NET drives headless Chromium through the platform's real sign-in and pages, as the end-to-end tests
do, but on a real database: the web host keeps its Persistence registrations, so every page goes through EF Core and
SQL Server (migrations, transactions, `Version` checks, the job lease, notifications and live updates). The commands
are in `CLAUDE.md` ("Build and test").

They run locally and in the nightly pipeline (`azure-pipelines-nightly.yml`), never on a PR: every class carries
`[TestCategory("LocalOnly")]` and `[CIOptInCondition(Functional.EnabledVariable)]`, and each test is inconclusive
unless `DEVOPSAPP_FUNCTIONAL_TESTS=1`; then no database, provider or host is started. One test is not local-only and
runs in CI: `CIOptInConditionGuardTests` fails if a local-only class lacks that attribute or also keeps
`[CICondition]`.

This project is separate from `Decasoft.DevOpsPlatform.EndToEndTests` so that project keeps its in-memory data and its
"no database call" guarantee. The two share, as linked source files, the provider server (`LocalOidcServer`), the
port helper (`LoopbackPorts`), the provider-only HTTP handler, the leak check (`LeakCheck`, `RefusedAzure`), the
scripted what-if (`ScriptedPreviews`) and the Chromium launcher (`Browser`). The SQL server choice and the container
start (`SqlServerForTests`) are shared with the SQL integration tests the same way.

## What runs

Each test class gets its own:

- database, `DevopsAppFunctional_<guid>`, on `DEVOPSAPP_TEST_SQL` or `.\LOCALHOST`, or with
  `DEVOPSAPP_SQL_CONTAINER=1` on a SQL Server container (the integration tests' pinned image) started once per run.
  The test applies the migrations with `MigrateAsync`; the host never migrates. The class cleanup deletes the
  database, even when stopping the host or the provider fails, and refuses to delete any whose name does not start
  with `DevopsAppFunctional_`. A class whose migration or host start fails deletes its database at once;
- `tools/LocalOidc` on `https://127.0.0.1:<port>` and the web host on `https://localhost:<port>`, both on Kestrel.
  Every port comes from the system through `LoopbackPorts`, which never hands out 7082, 7092 or 7190, the ports of
  the app run by hand on this machine;
- a `FakeTimeProvider` started at the real time. It stands still, so a page's own timers never bring a change in:
  only a pushed event can. It moves one second after each test, so a later sign-in never counts as before an earlier
  sign-out. A step that waits for a preview never moves it while a pass holds the preview job's lease, however slow
  the pass, so only the job's event brings the outcome in. It moves it, in 5-second steps up to 2 minutes, only once SQL
  has shown that preview unfinished and the lease free for 6 seconds: the job then waits on a retry timer of this
  clock, which a pass that crashed or met a held lease sets at most `Previews:LeaseRenewAfter` (a minute) ahead. Past
  30 seconds of such moves the page's own check can bring the outcome in too. A pass that lost its lease without a
  confirmed renewal retries only after `Previews:LeaseDuration` (10 minutes), past that bound, and the step fails
  saying so. Whatever the clock, the step gives up after 2 minutes of real time.

At the start of a run, the suite deletes its own databases (`DevopsAppFunctional_` names only) made over an hour ago:
a run that was stopped never reached its class cleanup. The databases' files go to the SQL Server's default data
folder, which on a developer's `.\LOCALHOST` is usually on C:.

The host refuses to start, naming what is wrong, unless its `ConnectionStrings:platformdb` and its database context
both name the class's own database, and every repository interface and `IUnitOfWork` resolve to the Persistence
implementations, with `JobLeases` built over them. The check runs as the first hosted service, before the preview
job or the notification cleanup job touch the database. A connection string in the machine's environment does not
move the host: the test's own setting wins over it.

Each test uses one browser context per person, signed in through the provider's user picker at 1280 px, and a
project of its own with a unique key: no assertion depends on another test's rows, request numbers or order. Every
Playwright action and assertion waits up to 15 seconds (`FunctionalRun.TimeoutMilliseconds`), locally and in the
nightly, where SQL runs in a container on the same hosted agent.

## Fakes only at the edges

- The what-if is `ScriptedPreviews`: the stack's storage account is created, and `stpreviewfails` fails.
- `IInventoryReader` and `IChangeFeed` are `RefusedAzure`, which records and fails every call; the inventory sync
  job is removed. The preview job and the notification cleanup job run on the test database.
- The Entra people search (`LocalOidcPeople`) answers with the provider's own users and their fixed oids, read from
  `tools/LocalOidc/TestUsers.cs`, so the Admin adds the people who sign in.
- The subscriptions and groups of Add environment (`FixedScopes`) are a fixed list; a test types its own group names.
- `Azure:Credential` is `None` and `OTEL_EXPORTER_OTLP_ENDPOINT` empty, checked at start.
- Any backchannel call to a host other than the provider, or any call to an Azure port, at any time in the host's
  life fails something: during the host's start, the class's start; during a test or between two tests, the next
  test's check; after the last test or while the host stops, the class cleanup.

## Tests

| Class | What it checks |
| --- | --- |
| `FlowTests` | The request flow, a to g, each its own test reaching its start through the shared steps in `FunctionalTest.Steps.cs`: a project with two environments and three members; create, preview and submit; approve one request and reject another; a production request's two approvals by two people (read back from SQL); no approval offered to the request's author; the approved scripts downloaded and audited, the request marked as run by its requester (status, run and audit entry read from SQL) and its stack then taking a new request; the bell and the request page changed by push, with no navigation counted by Playwright. |
| `RoleMatrixTests` | One test per role in `AppRoles.All`, and one for an account with no role. Whether each action of `AuthorizationTable.Rows` should be offered comes from the table, the provider's roles and `VisibilityTable.RequestRows` at run time; the only hand-written list is `RoleMatrix`, which maps each action to its entry point (a test ID and a page) or says why the UI has none. An offered action is finished and its row read from SQL (exactly one where it writes one); a refused one is not drawn, its own address answers access denied or not found where it has one, and no table's row count changes while the person views those pages. A refused action is never attempted, since the UI does not offer it: the counts show that viewing writes nothing, not that the service refuses the write, which the unit tests and WebTests cover. Journeys: a role offered New request takes it through the preview to Awaiting approval, a role offered Approve approves another person's request, a role offered Download gets the file, and a role offered Mark as run marks its own approved request (status, run and audit entry read from SQL). Each test lists every failing action of its role. |
| `RoleMatrixTests` (rules) | What the services enforce beyond the table: only the version's author is offered another preview; no role is offered the approval of its own request; the requester cancels their own open request and no other non-Admin is offered Cancel; a non-member and a Viewer read a project's request as not found. |
| `FixtureTests` | The port helper skips 7082, 7092 and 7190 when the system offers them; the cleanup refuses a database not named for these tests; the class cleanup runs every step after one fails and keeps each failure. |
| `StartupRefusalTests` | The class fixture refuses, and leaves no database behind, a host on an in-memory repository (named), a host whose `ConnectionStrings:platformdb` names another database (the setting named), and a host that calls an Azure port while it starts; a connection string in the machine's environment leaves the host on the class's own database. |

The inventory's actions are checked for the entry point and the direct address only: finishing them needs the
inventory reader. Approve removal has no entry point here at all, since it shows only on a refused removal of a scan.
Download has no direct address in the matrix: it needs a one-time token that only the page offering Download hands
out, so a made-up one is refused for every role alike; `RequestScriptsEndpointTests` (WebTests) covers its refusals.

## Screenshots and traces

Each run writes to `bin/<configuration>/net10.0/functional-results/<UTC start time>/<test>/`:

- `<nn>-<step>-<user>.png`: one full-page screenshot per step, whether the test passes or fails;
- for a failing test, `failure-<user>.png` of each person's page and `trace-<user>.zip`, one Playwright trace per
  person's browser context (open with `playwright.ps1 show-trace`);
- `download-<user>.zip`, the scripts a test downloaded.

The screenshots are **not compared to approved images**, on purpose:

- real data changes on every run: request numbers, times and generated names;
- the look of each screen is already pinned by the end-to-end project's `VisualTests` on fixed data;
- Linux approved images don't exist yet;
- a pixel failure here would be about data, not function. The functional checks are on the page and the SQL rows.

They are for a person reviewing a flow and for working out why a run failed. The nightly pipeline publishes the
folder as the artifact `functional-results-attempt-<n>`, green or red. The folders are not cleaned up; delete old
ones by hand.

## One-time setup per machine

As for the end-to-end tests (`tests/Decasoft.DevOpsPlatform.EndToEndTests/README.md`): a trusted development
certificate that lists `127.0.0.1`, and Chromium for the Playwright version in `Directory.Packages.props`. Locally
the tests need SQL Server on `.\LOCALHOST` (or `DEVOPSAPP_TEST_SQL`) with rights to create and drop databases.
