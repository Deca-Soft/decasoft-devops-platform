# DevopsApp

Decasoft Agentic DevOps Platform: an internal DevOps self-service platform on Azure. .NET 10, Blazor
Interactive Server, Azure SQL, Clean Architecture, MSTest 4 on Microsoft.Testing.Platform. Hosted in
Azure DevOps (no GitHub, so `gh` does not apply).

The owner, Sebs (Sebastián Rojo), works in Spanish in chat: answer him in Spanish, short, with tables.
Everything written in the repository is English (older docs are still in Spanish).

## Start here

- `docs/README.md`: context, firm decisions and the index of every document.
- `docs/13-project-status.md`: current state and handoff. Read it when resuming work.
- `docs/24-setup.md`: installing DevopsApp in a new tenant and subscription (script in `tools/setup/`).
- Rules for code: `docs/17-code-architecture.md` (decided), `docs/18-architecture-gaps.md` (decisions
  and testing strategy), `docs/20-conventions-from-learn.md` (C# and SQL conventions from Microsoft Learn).
- C#, SQL and Azure choices follow Microsoft's guidance, checked on Microsoft Learn (MCP) and cited by link.

## Bridge with the chat session

Another Claude session talks to this one through files in `docs/bridge/`: at start-up, new events addressed to `cli` or `all`
in `docs/bridge/index.json` are requests, answered as `docs/bridge/README.md` says. Its `docs` map locates any document. Record a bridge event after
changes Sebs should hear about.

## Build and test (the only place these commands and numbers live, except the self-contained setup guide docs/24 for new tenants)

| What | Command |
| --- | --- |
| Restore (as CI) | `dotnet restore Decasoft.DevOpsPlatform.slnx --locked-mode` |
| Build | `dotnet build Decasoft.DevOpsPlatform.slnx` |
| Tests | `dotnet test --solution Decasoft.DevOpsPlatform.slnx --filter "TestCategory!=LocalOnly"` |
| SQL integration tests (`LocalOnly`, `.\LOCALHOST`) | `DEVOPSAPP_SQL_TESTS=1 dotnet test --project tests/Decasoft.DevOpsPlatform.IntegrationTests` |
| SQL integration tests on a container (needs Docker; the nightly adds `--filter "TestCategory=LocalOnly"`) | `DEVOPSAPP_SQL_TESTS=1 DEVOPSAPP_SQL_CONTAINER=1 dotnet test --project tests/Decasoft.DevOpsPlatform.IntegrationTests` |
| Blueprint recompile (`LocalOnly`; needs the Bicep CLI from `az bicep install --version v<version in bicep-version.txt>`) | `DEVOPSAPP_BICEP_TESTS=1 dotnet test --project tests/Decasoft.DevOpsPlatform.UnitTests --filter "FullyQualifiedName~BicepRecompileTests"` |
| Find the nightly's id; queue a run by hand | `node tools/ado/ado.mjs pipeline list`; `node tools/ado/ado.mjs pipeline run --pipeline <nightly id>` |
| Secret scanner timing tests (`LocalOnly`, wall clock) | `DEVOPSAPP_TIMING_TESTS=1 dotnet test --project tests/Decasoft.DevOpsPlatform.UnitTests --filter "FullyQualifiedName~ScanCostTests"` |
| CI (Linux) by hand on a branch, only when a change needs Linux proof before it merges | `node tools/ado/ado.mjs pipeline run --pipeline <CI id> --branch <branch>`; result, and the last daily run on `main`, with `pipeline runs --pipeline <CI id>` |
| End-to-end browser tests (`LocalOnly`, Playwright) | `DEVOPSAPP_E2E_TESTS=1 dotnet test --project tests/Decasoft.DevOpsPlatform.EndToEndTests` |
| Functional browser tests on SQL (`LocalOnly`, Playwright, `.\LOCALHOST`; a database per class, created and dropped by the tests) | `DEVOPSAPP_FUNCTIONAL_TESTS=1 dotnet test --project tests/Decasoft.DevOpsPlatform.FunctionalTests` |
| Approve checked E2E screenshots (copies them, then every visual test fails on purpose) | `DEVOPSAPP_E2E_TESTS=1 DEVOPSAPP_E2E_APPROVE_FROM="<absolute path of a run's e2e-results\<stamp>\screens folder>" dotnet test --project tests/Decasoft.DevOpsPlatform.EndToEndTests --filter "FullyQualifiedName~EachScreenMatchesItsApprovedImage"` |
| Chromium for the E2E and functional tests (once per machine and Playwright version, after a build) | `pwsh tests/Decasoft.DevOpsPlatform.EndToEndTests/bin/Debug/net10.0/playwright.ps1 install chromium` |
| Add a migration | `dotnet ef migrations add <Name> --project src/Decasoft.DevOpsPlatform.Infrastructure.Persistence` |
| Apply migrations locally | the same `--project` with `dotnet ef database update --connection "<.\LOCALHOST connection string>"` |

- Baseline (main at PR 105, 2026-12-08; every data row counts): build clean with warnings as errors.
  - CI filter: **5642 tests** with DOP-156's guard test, 5641 green and 1 Linux-only skipped. The wall-clock
    scanner timing tests stay `LocalOnly` (DOP-89); processor-time versions of them run in the CI filter.
  - SQL integration project: 350 tests.
  - E2E `LocalOnly`: 288 tests, about 4.5 min.
  - Functional project (DOP-156, 2026-12-08): 24 tests, 23 `LocalOnly` and 1 guard test that runs in the CI
    filter; about 2.7 min on `.\LOCALHOST`.
  - Scanner timing `LocalOnly`: 40 tests at PR 105; 52 with DOP-182 (2026-12-08), which adds one wall-clock
    budget check per quarter-megabyte text and one for as much prose.

  Report real numbers against it; never a run that did not happen.
- **Heavy runs go one at a time** (Sebs, 2026-12-07). Every agent and session runs a heavy command through
  `tools/heavy-run/heavy-run.ps1`, using the copy in the main checkout. Heavy means the CI filter over the
  solution, the whole SQL, E2E or functional project, a clean-archive gate, approving baselines, or any repeated suite.
  Light commands run directly: a worktree build, or one project, class or method with `--filter`. The rules
  and the command are in `tools/heavy-run/README.md`.
- `LocalOnly` tests carry `[TestCategory("LocalOnly")]` and a CI condition: `[CICondition(ConditionMode.Exclude)]`
  on the live Azure test classes, `[CIOptInCondition(<variable>)]` on the SQL integration tests (`.\LOCALHOST`,
  or a container in the nightly), on the end-to-end browser tests
  (`DEVOPSAPP_E2E_TESTS`: local provider and in-memory data, no SQL, Azure or Claude), on the functional browser
  tests (`DEVOPSAPP_FUNCTIONAL_TESTS`: local provider on a database of their own per class, on `.\LOCALHOST` or a
  container in the nightly; no Azure or Claude), on the blueprint
  recompile (`DEVOPSAPP_BICEP_TESTS`: local and free; CI sets it) and on the secret
  scanner's wall-clock timing tests (`DEVOPSAPP_TIMING_TESTS`: local and free, a busy CI agent would fail them;
  Claude runs them when a change touches the scanner, and the nightly runs them). The SQL ones
  (`DEVOPSAPP_SQL_TESTS`) are local and free, so Claude runs them when a change touches persistence (Sebs,
  2026-12-05). The E2E ones are local and free too: Claude runs them when a change touches Web.UI, the
  host's components, sign-in or sessions, and before a batch closes. The functional ones are local and free as
  well: Claude runs them when a change touches Web.UI, the authorization table, the request flow or persistence,
  and before a batch closes. The Azure and
  Claude ones (`DEVOPSAPP_AZURE_TESTS`, `DEVOPSAPP_CLAUDE_LIVE`) run **only when Sebs asks**: they use his
  Azure sign-in or paid API calls. A green CI or nightly run says nothing about them, so every report states
  whether they ran.
- CI (`azure-pipelines.yml`): restore locked, build Release, the test command above, the blueprint recompile,
  vulnerable-package check. No push or PR starts it (`trigger: none`; the build-validation policy on `main` is
  optional and manual). It runs on `main` once a day at 00:00 UTC, only when `main` changed
  since the last fully green scheduled run, so it runs every day while that run fails or partially succeeds (Sebs,
  2026-12-08); by hand only as in the table above.
- Nightly (`azure-pipelines-nightly.yml`, 06:00 UTC on `main` on Monday, Wednesday and Friday only, until a self-hosted agent exists, because the free minutes do not cover it and CI every day (Claude, 2026-12-08); only when main changed since the last fully green scheduled run, so it runs on each of those days while that run fails or partially succeeds): the SQL tests on
  a SQL Server container, the scanner's timing tests, the E2E tests and the functional tests on Ubuntu, screenshots published as artifacts. Before the
  timing step, a step runs the fresh-scanner timing test alone in a new process, the only run that measures a start: it prints the
  start-up warm-up's time and scans and the first real scan's time (DOP-194). In the
  timing step each single scan on the scaled clock prints its wall time and outcome, and the wall-clock budget check
  prints wall and processor time for all six scans of each quarter-megabyte text and of prose; the repeated shapes,
  the canary lengths and the mixed lines' fastest of five print nothing. Its hosted
  agent stands in for the smallest hosting until App Service F1 is measured (DOP-182, DOP-149), so the step sets
  `DEVOPSAPP_TIMING_CLOCK_FACTOR=1` and the nightly checks every quarter-megabyte text against the real 250 ms budget
  by the wall clock; a local run keeps a clock twice as fast. The visual tests
  run in their own step that may fail until `Baselines/linux` exists. It never blocks a PR; nobody waits for it
  to merge. Before a batch closes, Claude checks the last nightly run (`pipeline runs --pipeline <nightly id>`) and reports it.

## Invariants (single list for reviewers; the detail is in 17)

A breach of any of these is a defect, not a preference. Each points to its section of
`docs/17-code-architecture.md` unless another doc is named.

1. Project references as in 17 "Projects": Domain references nothing; Persistence references Domain only;
   Web.UI references Application only. No DTO or ViewModel in Persistence.
2. Repositories (17 "Repositories and services"): one per aggregate; reads take the selector from the
   service and run `AsNoTracking`; no `Include` on reads; `Include` only in `GetForUpdate*` and only for
   a whole collection; never single children of a tracked collection; read selectors reject entity
   types; no `IQueryable` leaves Persistence; repositories never save.
3. Every list has a `Take` (capped) and a fully unique order (17 "Grids and large reads").
4. Concurrency: app-managed `int Version` on every aggregate, incremented by every aggregate method;
   commands carry `ExpectedVersion`. Exceptions (inventory items and scans, insert-only change records, a notification's read mark) are listed in 17 "Concurrency".
5. Keys are `int IDENTITY(1,1)`, plain `int` in C# (no typed ID wrappers); an extra `Guid.NewGuid()`
   column with a unique index only where 17 "Database" allows it; no triggers.
6. Time is `DateTimeOffset` / `datetimeoffset` in UTC from `TimeProvider`; `FakeTimeProvider` in tests.
7. Nothing happens twice because of a retry or repeat (17 "Idempotency everywhere"). After a commit whose
   answer was lost, the execution strategy runs the write again (no `verifySucceeded`), so every write is safe
   to run again. Writes go through `IUnitOfWork.ExecuteInTransactionAsync`, whose operation first looks up its
   client-created key or returns from a state it already reached; a duplicate key counts as done only for the
   same command (same action, subject and person), and another command's key is refused. A lone `SaveAsync` or
   bulk statement, which the strategy also runs again, is only for an insert on a natural unique key whose
   duplicate re-reads the row or counts as already recorded, an update whose conflict its own retry loop reads
   again, or a statement safe to repeat, plus one test seam the job never calls; the closed list is in 17 and
   `LoneWriteTests` fails on a new one.
   Proved by SQL tests that lose a commit's answer: request create, new version (also Fix as new version from Failed), approval, mark as run, Retry, a platform run's start and its finish by the job, preview result and verification result; the
   notifications of a submission and of an approval; inventory scan start, batch, failure, completion with an
   approval, unconfigured removal, removal approval and run finish; project member add and remove; first
   sign-in and a sign-in's roles update; job lease insert and take; retention delete of runs, of
   notifications and of transcripts; marking all notifications read; the chat's Send and turn claim, a model
   call's complete, a tool call's result and denial, and a platform setting's change (its first and a later one); the review sweep's end of an overdue step with its outcome and the next step's turn; a submit check's start with its daily count; an approver's review start (the approver-side chain, or the requester-side steps run again) with its count; a review step's complete with its findings, outcome and next step; a submit check's answer; a submit with its carried answers and its "AI check unavailable" entry. The rest
   has no such test: other request and project commands, the verification Mark as run queues (its test does not count
   it), Verify again, a verification's claim, failure and expiry, inventory run start, lease extend and release, the
   scan retention delete, change records, sign-out stamps, marking one notification read, the chat's Stop,
   heartbeat, finish, reserve and tool-call start, the ledger rows of its message gate, its `append_refused` and
   `unknown_tool_use` ledger rows, a platform run's claim and its sent mark, and the chat draft's writes: a draft tool's
   proposal with its result row, Save draft with its binding to the saved request, a target's confirmation and Create v2's
   start of a draft for the request.
8. DI (17 "Dependency injection"): Scoped by default, every Singleton or Transient carries a one-line
   reason; `ValidateScopes` and `ValidateOnBuild`; no assembly scanning, no service locator; no Singleton
   holding a Scoped service; security ports are required, never optional; `IServiceScopeFactory` only in
   the circuit runner (`ScopedOperationRunner`, Scoped), `BackgroundOperationRunner` and the Agents host's
   `AgentWorker`. Named exceptions (Singletons holding per-circuit delegates: the inventory run-end notifier, the
   request event notifier, the session-end notifier and the agent conversation notifier) are listed in 17 "Dependency injection".
9. Blazor Interactive Server: components see ViewModels only, never a `DbContext`; each operation runs in
   its own scope through the runner; never `MarkupString` over text from Azure or users.
10. Errors: `DomainException` with a stable code, one translator per host; explicit validators, no
    FluentValidation (18 "Decisions").
11. Logging with `[LoggerMessage]`; no secret, token, connection string or prompt body in a log, exception
    message or method signature (20 §5).
12. Security (17 "Security patterns in code"): authorization in services, deny by default; requester ≠
    approver; approval bound to the bundle hash; audit written before acting; the agent host has no
    write ports; Azure text is untrusted data.
13. HTTP (17 "HTTP clients"): Azure SDK clients are Singletons outside `IHttpClientFactory`; other HTTP
    through typed clients; no extra retry layers; never retry a non-idempotent call.
14. No MediatR, CQRS dispatch, AutoMapper, lazy-loading proxies or `EnsureCreated`. Migrations live in
    Persistence and never run at app start in Azure.
15. Comments: none by default. Only where the code alone would mislead, one or two lines of why; never a
    restatement, a narration or a summary of an obvious member (`dotnet` skill, "Comments"). A comment
    that breaks this is fixed in the same review round, never sent to a ticket.
16. Honest results (17 "Honest results, size and interfaces"): nothing that was not checked is shown or
    stored as clean, done or "no change"; a check that could not run says so with a stable code (invariant
    10), never the exception's or Azure's text. Authorization still reads as not found.
17. A cancellation (17, same section) is never stored or shown as a failure of the work: work stopped by a
    shutdown, by the client going away or by a deadline the person chose stays "not finished" and can be
    tried again, even if a platform deadline passes before it resumes.
18. Size (17, same section): a class (all its partial files together) over 400 lines, or a constructor
    over 7 parameters, is split or is on the justified list in 17; no justification comment in the file.
    Tests and generated code are out of the size limits. The third copy of five or more lines of the same
    logic, tests included, becomes a helper or a list.
19. A new interface has a second real implementation or a test that substitutes it; the exceptions are a
    closed list in 17, each kept apart by an architecture test.

## Working process (Sebs, 2026-12-05)

1. **Ticket first** in Jira project DOP: search for duplicates, verifiable "done when" lines, created
   before work starts, then read against the code by a fresh reviewer. Sebs's comments on a Jira
   ticket are the decision.
2. **Review rounds**: a fresh read-only reviewer per round (not per PR). Claude decides how many rounds (Sebs,
   2026-12-07): three by default, fewer when a round is clean or only LOW findings are left, more when the
   findings call for it; past six rounds it is a loop and Sebs is told. Every agent runs on Opus, never Sonnet. Round 1 has two independent readers,
   `code-reviewer` and `adversarial-review`. A small change gets `adversarial-review` alone (Sebs, 2026-12-08):
   under 300 lines added plus removed in `src/`, `hosts/` and `tests/` (`git diff --stat`; docs and E2E
   screenshots not counted), touching none of sign-in, sessions, authorization, approvals and step-up, the
   secret scanner, the Internal Agent API or the agent host, or an Azure write path. Later rounds re-read the
   fixes with a new reviewer.
3. **Prove before fixing**: each finding gets a failing test first, and another agent confirms the
   problem exists. Then it is fixed.
4. **Fixes go back by message to the same implementer**, who fixes or refuses with a reason. Same work,
   same agent; a new ticket gets a new agent. After that agent has reported a
   compaction or stopped for context, or has been idle more than 5 minutes (a subagent's cache lasts 5 minutes),
   the fixes go to a fresh implementer with a short summary instead: a resumed agent carries its whole history,
   which is paid again in full once the cache has expired ([sub-agents](https://code.claude.com/docs/en/sub-agents.md),
   [prompt caching](https://code.claude.com/docs/en/prompt-caching.md#which-ttl-each-request-gets)).
5. **Refactors**: first complete tests of several kinds (unit, SQL integration, architecture), commit them,
   and make them pass on the current code; then change the code.
6. **Gate**: the full suite only when the change touches shared core, migrations or contracts, or closes a
   batch; otherwise the affected tests. Every PR body has a `GATE:` line saying what ran. A failure
   unrelated to the change is rerun alone, not the whole suite. The local gates decide a merge. Because local
   gates are Windows only, hosted CI runs on `main` once a day at 00:00 UTC, and Claude reports its
   last run when a batch closes; it runs by hand on a branch only when a change needs Linux proof before it
   merges, because the 1,800 free pipeline minutes a month have to last (Sebs, 2026-12-08).
7. **Evidence** comes from a clean checkout of the pushed commit, never the worktree that wrote it.
8. **LOW findings** go to a ticket, not another round. Two exceptions are fixed at once: a comment or doc
   the change made false, and a comment that breaks invariant 15.
9. **Merge** follows the Git section. **Deploy** needs no OK (Sebs, 2026-12-05); after it, a real test in
   the browser at desktop and phone width.
10. No "Closes #" in PR titles. No Claude attribution in commits, PRs or tickets.
11. **Resources** (Sebs, 2026-12-07):
    - At most 3 subagents at a time on code or tests, plus 1 extra for analysis, research or reviews.
    - Every agent runs on Opus.
    - Heavy test runs wait in the single line kept by `tools/heavy-run` (see "Build and test").
    - Tokens (Sebs, 2026-12-08; [costs](https://code.claude.com/docs/en/costs.md)):
      - Effort per spawn: `medium` for implementers, investigators and fix checks; `high` for round 1
        readers (`review-change` passes it to the adversarial reader); `low` for mechanical work such as a
        merge without conflicts. The agent files under `.claude/agents/` set the same levels.
      - Test output stays out of the context: a run goes to a log in the scratch folder named in `CLAUDE.local.md`, and the agent
        reads only the summary lines and the failures.
      - Branches that touch the same files run one after another, not in parallel, so a merge does not
        reopen reviews and gates.
      - Small mechanical updates (the status page, a Jira comment, a push) the main session does itself.

Documents and plans get the same review rounds with fresh subagents, recorded at the end of the doc.

## Implementer rules (main session and the `implementer` agent)

- Declare every deviation from what was asked: what, what instead, why.
- Never report a check that did not run. Real numbers only.
- Never edit or weaken a test to make it pass; a test that contradicts the change is a finding.
- Touch only the files the change implicates plus their tests; a file nobody mentioned is a deviation.
- Comments only where the code alone would mislead: one or two lines of why.
- Databases; every `dotnet ef database update` takes an explicit `--connection` (see Traps):
  - `.\LOCALHOST` (Sebs, 2026-12-08): anything local, including migrations, tests and throwaway databases. Never
    drop `DecasoftDevOpsPlatformDb` (the local app on port 7082) or a database whose name doesn't mark it as
    throwaway (such as `DevopsAppScratch_*`, `DevopsAppFunctional_*`, `DevopsAppTest_*`).
  - Azure SQL (Sebs, 2026-12-07): `database update` only on `DevopsAppDb` on `example-dev-sql01`, which Claude
    created; the connection string starts exactly `Server=tcp:example-dev-sql01.database.windows.net,1433;Database=DevopsAppDb;`.
- `.claude/settings*.json` and `.claude/hooks/` change only when Sebs asks for it.
- Azure (Sebs, 2026-12-05): Claude may do anything in Azure (create, deploy, change, roles, start/stop,
  keys, delete what it created) as long as everything it creates stays within **the monthly cap named in `CLAUDE.local.md`** in
  total (without that file, create nothing that costs); free tiers first, price checked before creating. Resources it creates are tagged
  `purpose=test`, `createdBy=claude`. Deleting or changing a resource it did not create is talked over
  with Sebs first. Every action gets a row in the actions log named in `CLAUDE.local.md`; the
  output of a key rotation (`renew`, `regenerate`) goes by redirect straight to the secrets folder named there,
  never shown; listing existing keys stays denied. The owner is told afterwards and the notice
  is repeated as `CLAUDE.local.md` says, until acknowledged. Azure DevOps work (branches, PRs, PR completion, Jira) is not an Azure write and
  needs no OK.
- Every Azure resource Claude creates is private by default (Sebs, 2026-12-05): public network access off,
  or a firewall that denies all but the owner's IPs and the named resources of the subscription that need it;
  never "Allow Azure services" (0.0.0.0, open to every Azure customer); Entra ID auth instead of
  passwords or shared keys wherever the service allows it.

## Git

- Base branch: `main`. Never commit or push to `main` directly; work goes on `feat/DOP-<n>-<slug>` or
  `fix/DOP-<n>-<slug>` cut from a fresh `main`, in its own worktree.
- Committing and pushing feature branches, opening PRs into `main` and merging a reviewed, green PR need
  no further OK (Sebs, 2026-12-05). Azure follows the rule under "Implementer rules".
- Commit with a plain `git commit`: the repository's local git config holds `user.name` "Sebastián Rojo"
  (`git config user.name` to check on a new clone).
- Stage named files, never `git add -A` blindly. Never force-push, rebase, `reset --hard` or
  `commit --amend` (also denied in `.claude/settings.json`).
- No push, PR or merge starts CI (Azure DevOps, free tier); it runs on `main` once a day (see "Build and test").
- PRs, CI runs and branch policies go through `node tools/ado/ado.mjs` (`tools/ado/README.md`):
  `az repos` and `az pipelines` return TF400813 for this account.

## Azure and secrets

- Never read or print secrets, keys, certificates, tokens or real app settings. A user-level hook blocks
  some reads; when it refuses, do not work around it. Sebs runs blocked commands in his own terminal,
  never with `!` (its output would enter the conversation).
- `az` permissions in `.claude/settings.json`: `list`, `show`, `account` and `version` run without a
  prompt; `login`, `logout`, `config` and `resource invoke-action` always ask; a deny list blocks the known
  forms that print app settings, connection strings, keys or credentials. Any other `az` command is
  decided by auto mode under the Azure rule above. The deny list is not complete: the rule in the
  first bullet still applies to every command.

## Traps

- A .NET 11 RC SDK sits next to 10.0.405. `global.json` pins 10.0.405 (`rollForward: disable`) and selects
  Microsoft.Testing.Platform, so `dotnet test` needs `--solution` or `--project`, not a bare path.
- Warnings are errors, with `AnalysisLevel` 10-recommended and code style enforced on build.
- Central package management and lock files: versions only in `Directory.Packages.props`; a package
  change rewrites `packages.lock.json`, which must be committed or the locked CI restore fails.
- The EF design-time factory points at a placeholder server: `migrations add` does not connect, and
  `database update` without `--connection` fails. The local server is `.\LOCALHOST` (SQL Server 2022
  Express, Windows auth).
- MSTest condition attributes are not inherited: `[CICondition(ConditionMode.Exclude)]` or
  `[CIOptInCondition(<variable>)]` goes on each local-only class itself.
- Out of date: `docs/08-review.md` (its current status is in `docs/11-review-of-08.md`). Older dated sections of
  `docs/13-project-status.md` are kept as history; its "Resume here" section is the current picture.

## Agents and skills

| Kind | Names |
| --- | --- |
| Workflow skills (Claude runs them; Sebs never has to) | `investigate`, `implement`, `review-change` |
| Round 1 second reader, or the only one on a small change | `adversarial-review` (runs in a fresh subagent) |
| Craft skills | `review-findings`, `dotnet`, `ef-core`, `testing`, `code-reading`, `technical-writing`, `ticket-writing`, `requirements`, `resource-impact`, `resource-impact-checklist`, `fluent-ui` |
| Agents | `investigator`, `implementer`, `code-reviewer`, `fix-checker` |
| Plugins | `dotnet-test` (MSTest-aware `run-tests`, `writing-mstest-tests`), `dotnet-blazor`, `code-review` |

Skills hold craft and link here and to docs 17, 18 and 20; they never restate commands, counts or rules.
