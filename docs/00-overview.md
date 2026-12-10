# Overview

Date: 2026-12-10 · The product, its architecture and the decisions that shape it, on one page. Each section links
to the document that holds the detail. Commands and test counts live only in [CLAUDE.md](../CLAUDE.md) "Build and test".

## The product flow

1. **Request.** A requester picks a blueprint (`storage-private.v1`, `appservice-private.v1`, `sql-database-private.v1`,
   `keyvault-private.v1`) and fills its parameters in a form, or drafts the request with the assistant in the chat. The
   assistant proposes; the person saves (`/requests/new`).
2. **Preview and check.** The platform checks the blueprint's compiled template, scans the parameters for secrets and runs
   an Azure what-if in a background job. An AI check reviews the request and the preview before it is submitted; the requester must answer its findings and the approver sees them, but it cannot approve, edit or block on its own.
3. **Approve.** An approver who is not the requester approves after signing in again with a second factor (step-up).
   Production needs two approvers. The approval is bound to the hash of the exact bundle that was previewed (`/approvals`).
4. **Run.** The requester or an approver downloads the approved script, runs it and marks the request as run. When an
   Admin has turned platform execution on, an Admin who approved that version may press **Run** instead, and the platform
   deploys it as a deployment stack.
5. **Verify and record.** After a run the platform checks Azure against what was approved. Every step is written to an
   append-only audit ledger in SQL before the platform acts on it, and a background job keeps an inventory copy of Azure.

## Architecture

```mermaid
flowchart LR
    Browser -- "Blazor circuit" --> Web["Hosts.Web"]
    Agents["Hosts.Agents"] -- "Internal Agent API (Entra token)" --> Web
    Agents -- "Claude Code CLI" --> Claude["Anthropic"]
    Web --> SQL[("Azure SQL")]
    Web -- "reads, what-if, deployment stacks" --> Azure["Azure Resource Manager"]
    Web -- "Graph" --> Entra["Microsoft Entra ID"]
```

| Project | May reference |
| --- | --- |
| `src/…Domain` | nothing |
| `src/…Application` | Domain |
| `src/…Infrastructure.Persistence` | Domain only, so a repository can't use a DTO or ViewModel |
| `src/…Infrastructure.Azure`, `src/…Infrastructure.Claude` | Application |
| `src/…Web.UI` (Blazor components) | Application only |
| `hosts/…Hosts.Web` | composition of the above; the only host with SQL and Azure |
| `hosts/…Hosts.Agents` | Application, Infrastructure.Claude and ServiceDefaults only |

`tests/Decasoft.DevOpsPlatform.ArchitectureTests/LayerReferenceTests.cs` fails on any other reference.
Detail: [17 "Projects and what each may know"](17-code-architecture.md#projects-and-what-each-may-know) and
[23 §2 "Components and trust boundaries"](23-agent-chat-design.md#2-components-and-trust-boundaries).

## Five decisions and why

| Decision | Why | Detail |
| --- | --- | --- |
| **The AI proposes, the platform decides, a person approves.** The assistant only reads and drafts; the platform's code checks the request; a person approves; the requester never approves their own request | A model can be wrong or be steered by text it reads from Azure; neither should reach a change | [12 §2](12-security-overview.md#2-the-agent-asks-the-platform-decides), [12 §8](12-security-overview.md#8-people-decide) |
| **Approval bound to the bundle hash, with step-up.** The approval covers the SHA-256 of the compiled template and parameters; a new version supersedes it; approving and running ask for a fresh sign-in with a second factor | What runs is exactly what was approved, and a left-open session is not enough to approve | [06 "Approval bundle"](06-deployment-model.md#approval-bundle), [17 "Security patterns in code"](17-code-architecture.md#security-patterns-in-code), [24 §11](24-setup.md#11-step-up-verification-mfa-on-each-approval) |
| **App-managed `Version` and idempotent writes.** Every aggregate carries an `int Version` that each of its methods raises, and commands carry the version they expect; every write is safe to run again after a lost commit answer | A stale page can't approve an older version, and the SQL retry strategy never applies a change twice. It covers every write, not only the ones that touch Azure: Azure SQL needs EF Core's retry strategy, the strategy runs again any write whose commit answer was lost, and it is set for the whole database context, so without this a retry would duplicate chat messages, notifications or audit entries ([Learn](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency#transaction-commit-failure-and-the-idempotency-issue)) | [17 "Repositories and services"](17-code-architecture.md#repositories-and-services), [17 "Idempotency everywhere"](17-code-architecture.md#idempotency-everywhere-sebs-2026-12-05) |
| **An agent host with no Azure role, no database connection and no write ports.** The model runs in `Hosts.Agents`, which reaches the platform only through the Internal Agent API's read and draft tools; its only Entra credential gets a token for that API, and its drafts are validated and stored by the Web host | The process that parses untrusted model output cannot change Azure or write to the database itself | [23 §2](23-agent-chat-design.md#2-components-and-trust-boundaries) |
| **Private-by-default blueprints, deployed as deployment stacks.** Public network access is off, or limited to the addresses the request names; SQL takes Entra ID sign-in only; storage refuses shared keys. One stack per blueprint instance | Safe defaults come from the template, not from each requester; a stack knows what it manages, so a last good version can be deployed again | `src/Decasoft.DevOpsPlatform.Domain/Blueprints/Templates/`, [06 "Convention: deployment stacks"](06-deployment-model.md#convention-deployment-stacks) |

## What is built today

| Built | Where |
| --- | --- |
| Entra ID sign-in with five app roles (Requester, Approver, BackupApprover, Viewer, Admin), an Entra check before each write, step-up on approval, Run and setting changes | `src/…Application/Security/`, `hosts/…Hosts.Web/StepUpEndpoint.cs` |
| Inventory sync from Azure Resource Graph to SQL, with a lease and a deletion guard | `/inventory`, `src/…Application/Inventory/` |
| Projects, members and environments mapped to resource groups (Admin) | `/projects` |
| Requests from four blueprints: what-if preview, submit, approval, script download, Mark as run | `/requests`, `/approvals`, `src/…Application/Requests/` |
| Platform execution as a deployment stack, behind a setting that is off on a new installation | `/settings`, `src/…Infrastructure.Azure/Executions/`, [24 §13](24-setup.md#13-platform-execution-the-deployment-identity-and-its-role-dop-170) |
| Verification of Azure after a run | `src/…Application/Verifications/` |
| Agent chat that drafts requests, and the AI check before submit, run by the Agents host | `hosts/…Hosts.Agents/`, `src/…Application/Conversations/`, `src/…Application/Reviews/` |
| Secret scanner over parameters and chat text | `src/…Application/Secrets/` |
| Live notifications and lists, pushed over the Blazor circuit | `src/…Application/Notifications/` |

Not built yet:

- **Hosting in Azure.** The platform runs locally against SQL Server; the first deployment to App Service is the last item
  in the queue ([22](22-platform-deploy-checklist.md) lists what it needs).
- **Change feed.** The Event Grid to Storage queue adapter exists (`src/…Infrastructure.Azure/Changes/`), but no job runs it.
- **The redacting app settings reader** of [14](14-app-settings-analysis.md).
- **Several prototype screens**: access requests, history, policies and budgets, and version compare (`prototype/`).

## Where tests live and what they prove

| Project | Proves | Runs |
| --- | --- | --- |
| `UnitTests` | Domain rules, services with hand-written fakes, the secret scanner, the blueprints | CI |
| `ArchitectureTests` | The invariants that code can check: references, DI lifetimes, authorization on every service, the closed list of lone writes | CI |
| `ComponentTests` | Each page or dialog alone in bUnit: loading, empty, error, no permission, clicks and keys | CI |
| `WebTests` | The Web host in memory: sign-in, cookies, the circuit's origin check, the Internal Agent API | CI |
| `IntegrationTests` | Repositories and migrations on real SQL, including writes whose commit answer is lost | Local, opt-in |
| `FunctionalTests` | Browser flows on a real SQL database per class | Local, opt-in |
| `EndToEndTests` | Browser flows on in-memory data, with screenshot baselines | Local, opt-in |
| `AzureTests` | Adapters against a live Azure test environment | Only when the owner asks |

All projects are under `tests/Decasoft.DevOpsPlatform.*`. The local-only suites, their switches and the nightly that runs
them on Linux are in [CLAUDE.md](../CLAUDE.md) "Build and test"; the strategy is in
[17 "Testing"](17-code-architecture.md#testing-sebs-2026-12-05) and [18](18-architecture-gaps.md).
