# Decasoft Agentic DevOps Platform

A self-service platform for Azure infrastructure. People request Azure resources from approved
blueprints (reviewed Bicep templates with fixed safe settings), through a form or an AI assistant built on Claude, and the platform previews, reviews,
approves and deploys them.

The assistant only reads and drafts. The platform decides: it previews every change in Azure
(what-if), an AI check reviews it, an approver decides with an MFA step-up, and the platform deploys
only the exact approved version and verifies Azure afterwards. A one-page tour is in
[docs/00-overview.md](docs/00-overview.md).

## Stack

.NET 10, Blazor Interactive Server with Fluent UI, Azure SQL with EF Core, Clean Architecture,
Microsoft Entra ID, Azure deployment stacks, MSTest on Microsoft.Testing.Platform, Playwright.

## Where to look

| To see | Open |
| --- | --- |
| The product in one page: flow, architecture, key decisions, what is built | [docs/00-overview.md](docs/00-overview.md) |
| The product, explained | [docs/demo/narration-script.md](docs/demo/narration-script.md) (narrated demo script) and [prototype/fluent/](prototype/fluent/) (clickable screens with a guided tour). Both were made before the code; some screens are not built |
| How it is built | [docs/17-code-architecture.md](docs/17-code-architecture.md), [docs/18-architecture-gaps.md](docs/18-architecture-gaps.md), [docs/20-conventions-from-learn.md](docs/20-conventions-from-learn.md) |
| Security | [docs/12-security-overview.md](docs/12-security-overview.md) (written at the design stage; what is built today is in [docs/00-overview.md](docs/00-overview.md)) |
| How it is developed with AI agents | The section below, [CLAUDE.md](CLAUDE.md) and [.claude/](.claude/) (agents, skills and permissions) |
| The code and its tests | [src/](src/), [hosts/](hosts/), [tests/](tests/) |

## How to read the docs

The documents under `docs/` are design records, closer to ADRs than to a manual. Each was written
while the platform was being built and carries a date; most end with their own review history. A decision
the owner took is tagged "(Sebs, date)"; a decision the main AI session took within his rules is
tagged "(Claude, date)".

Read them in this order:

1. [docs/00-overview.md](docs/00-overview.md): the product, the architecture and the five decisions
   that shape it, each linked to its detail.
2. [docs/README.md](docs/README.md): the index. Documents marked "Historical" are early planning or
   superseded: they show how the design got here, not how the code works today.
3. [docs/17-code-architecture.md](docs/17-code-architecture.md) is long on purpose: it is the rule book
   the code and its architecture tests follow. Look up a section from the overview instead of reading
   it end to end.

Older documents (01 to 04) are in Spanish. Everything newer is in English.

## How this is built with AI agents

One person, Sebastián Rojo ("Sebs"), owns the project. AI agents (Claude Code) write the code, the
tests and most of the documents. The rules both sides follow live in [CLAUDE.md](CLAUDE.md); the
agents and skills in [.claude/](.claude/).

### What the owner does

| Area | What Sebs does |
| --- | --- |
| Product | Decides the scope, what the platform may and may not do, and the order of the work |
| Rules of work | Sets the process, the invariants and the limits the agents work under, and changes them |
| Decisions | Takes the product and policy decisions; his comment on a Jira ticket is the decision, and docs record it as "(Sebs, date)" |
| Findings | Decides which review findings are real problems and which are out of scope |
| Testing | Tries each batch by hand in the browser; what he finds becomes tickets (for example, five fixes from his first test of the request flow) |

### What the agents do

| Agent or skill | Work |
| --- | --- |
| Main session | Writes the ticket, plans, sends work to subagents, decides within the owner's rules (how many review rounds, merging a reviewed and green PR) and reports |
| `investigator` | Reads the code and says what it does today, with a file and line behind every claim; read-only |
| `implementer` | Writes the code and tests for an agreed change, builds and runs the tests; never commits or pushes |
| `code-reviewer`, `adversarial-review` | Round 1 readers: a regular review and a cold, adversarial one, each fresh and read-only |
| `fix-checker` | A later round: reads each fix again and says whether the finding is fixed |

### The controls

- **Ticket first.** Every change starts as a Jira ticket with "done when" lines someone else can check,
  read against the code by a fresh reviewer before work starts.
- **Fresh reviewers.** Each review round gets a new read-only reviewer that has not seen the
  conversation. Round 1 has two independent readers, one of them adversarial (one adversarial reader alone on a small change). Past six rounds the
  owner is told.
- **Prove before fixing.** Each finding gets a failing test first, and another agent confirms the
  problem exists. Then it is fixed.
- **Real numbers only.** A report gives the test counts that actually ran against a stated baseline,
  and says which local-only suites did not run. A check that did not run is never reported.
- **Tests are not weakened.** An agent never edits a test to make it pass; a test that contradicts a
  change is reported as a finding.
- **Invariants checked by code.** The rules in [CLAUDE.md](CLAUDE.md) "Invariants" are enforced by
  architecture tests where possible (`tests/Decasoft.DevOpsPlatform.ArchitectureTests`).
- **Permissions.** [.claude/settings.json](.claude/settings.json) holds allow, ask and deny lists: no
  force-push, rebase, hard reset or amend, and the known commands that print secrets are denied. Azure
  writes follow a written rule: a monthly spending cap, private by default, and every action logged.
- **Shared resources.** Heavy test runs wait in a single queue ([tools/heavy-run/](tools/heavy-run/)),
  at most three agents write code at once, and hosted CI runs once a day to limit hosted CI
  minutes.

## License

All rights reserved, Sebastián Rojo and DecaSoft LLC. The code is published to be read and evaluated, not to be
used or copied; see [LICENSE](LICENSE).

## About this copy

This is a public copy of a private repository, shared to show how the project is designed and
built. Some internal planning documents and working notes are not included, so a few links point to
files that are not here. Tenant, client and organization identifiers were replaced with example
values throughout the history.
