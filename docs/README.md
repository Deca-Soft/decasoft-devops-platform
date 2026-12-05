# DevopsApp — documentation

Product: **Decasoft Agentic DevOps Platform**. Start with [00-overview.md](00-overview.md); current state: [13-project-status.md](13-project-status.md).

An internal DevOps self-service platform on Azure. This folder holds the business architecture (docs 01–12), the technical architecture the code follows ([17](17-code-architecture.md), with the decisions in [18](18-architecture-gaps.md) and the conventions in [20](20-conventions-from-learn.md)), and the setup and deploy guides (24, 22). Older documents are still in Spanish.

## Summary in one line

The AI proposes, the person decides, the platform executes: developers ask for infrastructure by chat, a read-only agent builds the Bicep template and the script, another agent explains the risks, DevOps approves, and everything is recorded in Azure SQL, with Azure Policy and budgets as a safety net.

## Context and firm decisions

- Built for small DevOps teams that receive many infrastructure requests and whose Azure estate is not yet in infrastructure as code.
- Stack: **everything on Azure**, **C# .NET with Blazor**, **Azure SQL**, Azure DevOps. **Clean Architecture**, defined in [17-code-architecture.md](17-code-architecture.md).
- The AI **never** has write permissions and never makes decisions; it only proposes and explains.
- **Whoever asks does not approve.** Human approval always, with a backup approver.
- Execution is **manual first** (DevOps runs the script with Azure CLI); **the platform later**, but only when the approver presses **Run**, never on its own.
- **Full history in Azure SQL** (not in Git). If the script changes, it is a new version and the earlier approval no longer counts.
- The **chat is central**: it removes the manual work of names, parameters and connections.

## Index

| File | Contents |
| --- | --- |
| [00-overview.md](00-overview.md) | **Start here:** the product flow, the architecture, five key decisions with links to their detail, what is built and not yet, and where the tests live |
| [01-arquitectura-de-negocio.md](01-arquitectura-de-negocio.md) | **Historical** (business stage, before the code; Spanish). Main document: actors, principles, flow, agents, execution, history, capabilities, Azure improvements, phases and open questions |
| [02-revision-de-la-propuesta.md](02-revision-de-la-propuesta.md) | **Historical** (business stage; Spanish). Independent critical review and what was adopted |
| [03-investigacion-de-mercado.md](03-investigacion-de-mercado.md) | **Historical** (business stage; Spanish). How Microsoft, Pulumi and others approach it, with sources |
| [04-alcance-del-prototipo.md](04-alcance-del-prototipo.md) | **Historical** (prototype stage; Spanish). Closed scope of the clickable prototype |
| [05-what-if-noise.md](05-what-if-noise.md) | What-if noise: deterministic filter + reviewer agent, safety rules and learning loop |
| [06-deployment-model.md](06-deployment-model.md) | Deployment model: every approved script is one Bicep deployment (deployment stacks), the 4-step script shape, rollback options, allowed out-of-band exceptions, data is never rolled back |
| [07-feature-catalog.md](07-feature-catalog.md) | **Historical** (planning before the code). Every promised feature: how to build it on .NET 10 + Azure, permissions, confidence and risks |
| [08-review.md](08-review.md) | **Historical** (superseded by 11). Independent review: verdict, findings table (coherence, scripts/Bicep, security) with severity and fix status, test results, open decisions |
| [11-review-of-08.md](11-review-of-08.md) | **Historical** (review of the prototype stage). Check of the independent review: current status of its findings, missed problems, what to settle before the first backend code |
| [13-project-status.md](13-project-status.md) | **Read first:** current state, decisions, open questions, shared links and demo material |
| [14-app-settings-analysis.md](14-app-settings-analysis.md) | Feasibility and security of reading app settings through a redacting component (three reviews; tenant test run on 2026-12-05, results in its "Tenant test results") |
| [15-ideas-from-agentic-platform.md](15-ideas-from-agentic-platform.md) | **Historical** (research before the code). Ideas taken from an earlier internal platform (one review) |
| [17-code-architecture.md](17-code-architecture.md) | Code architecture agreed with Sebs: Clean Architecture, SOLID, repositories without DTOs, DI rules (Scoped by default) |
| [18-architecture-gaps.md](18-architecture-gaps.md) | Decisions that complete doc 17 and the testing strategy: risks, decisions, test levels, local-only tests, first sprint |
| [20-conventions-from-learn.md](20-conventions-from-learn.md) | C# and SQL conventions taken from Microsoft Learn, each with its link, and where Learn differs from 17/18 (one review) |
| [21-claude-config-from-delnorte.md](21-claude-config-from-delnorte.md) | **Historical** (research; the configuration in use is `.claude/`). Claude configuration ideas from an earlier project (three reviews) |
| [22-platform-deploy-checklist.md](22-platform-deploy-checklist.md) | What to check in App Service before the first deploy of the platform: sign-in settings and environment |
| [23-agent-chat-design.md](23-agent-chat-design.md) | Final design of the agent chat: Agents host, request catalog, transcripts, audit, limits, UI, red-team suite and build plan (DOP-72) |
| [24-setup.md](24-setup.md) | Setting up DevopsApp in a new tenant: app registration and roles (script in `tools/setup/`), redirect URIs, Graph permissions, first Admin, local database, configuration and first run |
| [25-secret-classifier-spike.md](25-secret-classifier-spike.md) | Spike: an in-process ONNX classifier for "possible secret in prose" before sending (DOP-81); three models measured, recommendation (DOP-104) |
| [19-skills-from-agentic-platform.md](19-skills-from-agentic-platform.md) | **Historical** (research; the configuration in use is `.claude/`). Skills taken from an earlier internal platform (one review) |
| [16-verification-sprint.md](16-verification-sprint.md) | **Historical** (plan before the code). What else the Azure test environment can verify, suggested order, keep or delete (one review) |
| [08-feasibility-validation.md](08-feasibility-validation.md) | **Historical** (planning before the code). Feasibility validation of every feature against official documentation, with a security review |
| [09-agent-review-rules.md](09-agent-review-rules.md) | Agent review rules, request checks, manual edits and approval |
| [10-platform-settings.md](10-platform-settings.md) | Platform settings, Admin role, sign-in and closed decisions |
| [12-security-overview.md](12-security-overview.md) | Security overview for IT. Started before the code, and its opening note ("nothing has been built") is out of date; what is built today is in [00](00-overview.md) |
| [demo/security-preview.html](demo/security-preview.html) | Narrated security overview (web page with voice) |
| [../prototype/README.md](../prototype/README.md) | Clickable HTML prototype (12 screens, in English): how to open it, demo scenarios and the component map for Blazor |
| [vistas/plataforma-vistas.es.html](vistas/plataforma-vistas.es.html) | Visual page with 7 views (connections, the path of a request, who does what, security layers, lifecycle, phases, dev vs test inventory), in Spanish |
| [vistas/platform-views.en.html](vistas/platform-views.en.html) | The same page in English |
| [mockups/es/nuevo-pedido.html](mockups/es/nuevo-pedido.html) | Mockup in Spanish: requester screen (chat + proposal) |
| [mockups/es/bandeja-aprobacion.html](mockups/es/bandeja-aprobacion.html) | Mockup in Spanish: approver screen (script, reviewer, Policy, approve) |
| [mockups/en/new-request.html](mockups/en/new-request.html) | Mockup in English: requester screen |
| [mockups/en/approval-inbox.html](mockups/en/approval-inbox.html) | Mockup in English: approver screen |
| [bridge/index.json](bridge/index.json) | Index that lets the Claude sessions talk to each other and find documents without reading everything (protocol in [bridge/README.md](bridge/README.md)) |

The HTML files open in any browser. The names of resources, projects and people in the views and mockups are examples.

## Next steps

The current queue lives in Jira project DOP and in "Resume here" of [13-project-status.md](13-project-status.md). Still open from the business stage:

- Answer the open questions of the business architecture document (01).
- Survey the current infrastructure and move 2–3 representative projects to Bicep.

## Review history

- 2026-12-07, general documentation review: the technical architecture is no longer "to be defined" (doc 17 defines it), doc 18 is described as decisions and testing strategy, the prototype has 12 screens, and doc 21 joined the index.
- 2026-12-07, round 1 of that review: the whole file translated to English, with the same structure and meaning; doc 14's tenant test marked as run.
