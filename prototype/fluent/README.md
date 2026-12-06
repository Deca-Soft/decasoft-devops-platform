# Prototype, Fluent 2 version

A copy of `prototype/` restyled with Microsoft Fluent 2 (themes Dark and Dark DS; Light built but not offered). Screens, texts and flows are the same as the original, which stays unchanged. Open `index.html`.

---

# Decasoft Agentic DevOps Platform: clickable prototype

The visual foundation for the Blazor implementation. Plain HTML, CSS and vanilla JavaScript with simulated interactions and sample data. It does not connect to Azure, Entra ID or a database. The chat, reviewer and Teams notifications are scripted.

## How to open it

Double-click `index.html`. It works from `file://` in any current browser (no server, no build, no ES modules, no `fetch`). Web fonts (Inter, JetBrains Mono) come from Google Fonts; offline, the page falls back to system fonts.

- **Role selector** (header): Requester · Martina Ríos, Approver · Sebastián Rojo, Backup approver · Lucía Gómez, Prod approver · Nicolás Vega, Admin · Sebastián Rojo. Switching role reloads the page as that person. The app itself has five Entra app roles: Requester, Approver, BackupApprover, Viewer and Admin. "Prod approver" here is a person in the production approver pool, not a role: production needs two approvals, a rule (`docs/07` §0).
- **Light / Dark** (header): follows the OS theme until you pick one; the choice is kept in `localStorage`.
- **Reset demo** (header): restores the sample data. State lives in `sessionStorage` (per tab) and is lost when the tab closes.
- **Pending counter** (header) and the badges in the nav count what needs the current role. A mock **Microsoft Teams card** appears bottom-right when something new needs the current role.
- **Demo clock**: the prototype runs on a simulated clock that starts at Dec 4, 2026 10:00 UTC and advances a few minutes per action, so ages and timelines look realistic. It is shown in the footer.

## Pages

| File | Screen |
| --- | --- |
| `index.html` | Home: what's waiting for the current role, demo scenarios, quick actions, environments expiring soon, recent activity |
| `new-project.html` | New project (golden path): standard stack in dev only, naming convention, RG and tags, managed identities and role assignments, Key Vault references, Azure SQL Entra-only, App Insights, Azure DevOps service connection and pipelines, cost vs budget, submit |
| `new-request.html` | Scripted chat with the assistant agent; the proposal builds as you answer: comparison, what-if, parameters (editable), clone plan, script preview, cost vs budget, Bicep viewer, "Run when approved" (disabled, Phase 3), submit or save draft |
| `my-requests.html` | Requests by status (mine / everyone), detail with versions, "what changed" between versions, approver feedback, timeline; create and resubmit a new version |
| `approval-inbox.html` | Pending list with age and type filter; request detail with versions, prod banner, what-if (Delete/Replace in red), explained script, clone plan, Azure Policy check, cost card, approvals required, decision panel (Approve / Request changes / Reject / Comment / View Bicep / View or copy script, manual mode, "Approve and run" disabled as Phase 3 on requests marked "Run when approved"); reviewer traffic light and "Ask the reviewer" |
| `execution.html` | Runs list; step-by-step simulated run, "Mark as run manually", failure with partial state and recovery options (Retry / Fix as new version / Redeploy last good), verification what-if, run history |
| `history.html` | Audit table filterable by project, person, type, date and text; related events are linked (break-glass → portal change → drift → adoption) |
| `inventory.html` | Tree subscription → resource group → resource; resource detail, tags, app settings, connections; drift panel (Adopt into template / Revert, each creates a request); orphaned resources; expiring environments (Extend / Delete) |
| `compare.html` | Pick project and two environments; Missing / Different / Same; "Make equal" starts the scripted request |
| `access-requests.html` | Request a role on a resource group with duration and justification, PIM-style expiry; break-glass elevation with mandatory follow-up |
| `policies-budgets.html` | Read-only Azure Policy assignments with compliance, budgets per project with spend and forecast bars |

Shared files: `assets/styles.css` (tokens and components), `assets/data.js` (sample data), `assets/app.js` (shell, state, domain logic, shared components).

## Guided demo with voice

Open `index.html` and click **▶ Guided demo** (bottom right). It walks through scenario A on the real screens: each step highlights an element, shows a title and plays its voice-over; **Next** performs the action. **Pause** / **Resume** stops and continues the voice and the automatic advance (both demos). **Auto** plays the whole tour on its own; **Exit** stops it at any time.

A second demo, **▶ DevOps fixes and approves**, walks through scenario F (edit by hand, validate, take the reviewer's suggestion, approve, requested vs approved). It has voice and captions. To regenerate the voice: `docs/demo/generate-voice-elevenlabs.ps1 -Narration narration-edit.json`, then copy `docs/demo/audio/f-*.mp3` to `tour/audio/`.

## Manual edits (scenario F)

**Edit by hand** (approval inbox, and My requests while a request is a draft or has changes requested) opens template, parameters and script. **Validate** runs basic syntax checks and platform rules (naming convention, resource group outside the request, added deletes); nothing is compiled and nothing talks to Azure. The reviewer proposes fixes that the person applies or dismisses. Saving needs a reason and creates a new version; changed commands are marked *Hand-edited*. An approver may approve their own edit, and the requester sees **requested vs approved** (`assets/editor.js`, components VersionEditor and RequestedVsApproved). What-if and cost are not recalculated after a hand edit.

## Admin and settings

The **Admin** role (at least one person, there can be more) opens **Settings** (`settings.html`): the settings of `docs/10-platform-settings.md`, the list of admins and the change log. A change needs a reason and is recorded as self-approved. In this prototype the values are recorded only.

Files: `tour/tour.js`, `tour/tour.css`, `tour/audio/*.mp3`. The audio was generated once from `docs/demo/narration.json` with `docs/demo/generate-voice-elevenlabs.ps1`; regenerate it only if the narration changes. Browsers may block sound until the first click on a page; the card then shows **▶ Play voice**.

## Demo scenarios

Each scenario can be started from **Home → Demo scenarios**. Starting one resets the data, sets the role and opens the first screen. Request IDs below assume a fresh start (the first new request is `PR-1051`).

### A. Happy path: make test match dev (Billing)

1. **Start A** (Requester, New request). Answer the chips: *Drop to S1* (or *Keep S2*), *Sounds good*.
2. *Edit parameters* → change one value (e.g. Function plan → Consumption) → *Apply changes*. Optionally *View Bicep*.
3. *Submit for approval* → PR-1051 is in review; the reviewer is yellow (public blob access copied from dev: parameter `storagePublicAccess = true`).
4. Header role → **Approver**. A Teams card appears. Open *Approval inbox* → PR-1051. In *Ask the reviewer* click *Why is public blob access a problem?*.
5. Write a comment (e.g. "Keep public blob access off in test: set storagePublicAccess to false.") → *Request changes*.
6. Role → **Requester**. *My requests* → PR-1051 shows the comment → *Create v2 with the assistant* → review "What changed from v1 to v2" (parameter `storagePublicAccess` true → false; the script keeps its 4 steps) → *Resubmit v2*.
7. Role → **Approver**. Inbox → PR-1051 v2 (green) → *Approve v2* (manual) → *Copy script*.
8. *Execution* → PR-1051 → *Mark as run manually* → confirm. Verification what-if comes back empty → **Verified**.
9. *History* → filter "PR-1051": submitted, reviewer report, question, changes requested, v2, resubmitted, approved, script copied, run, verification, verified.

### B. Destructive prod change (Customers)

1. **Start B** (Requester). Chips: *Include it, match test exactly*, *Understood*. The what-if shows **Replace** of `sqldb-customers` and **Delete** of a firewall rule in red, prod banner with locks, cost over budget.
2. *Submit for approval*. It needs **two approvals** (Sebastián Rojo and a second production approver).
3. Optional: role → Approver → inbox → PR-1051: reviewer red, "Approvals 0 of 2".
4. Role → **Backup approver** → inbox → PR-1051 → comment (e.g. "Replacing the prod database drops customer data. Exclude the database.") → *Reject*.
5. Role → **Requester** → *My requests* → PR-1051 → *Create v2 with the assistant* (database excluded) → *Resubmit v2*.

### C. Failure mid-run (Logistics, PR-1046)

1. **Start C** (Approver, Execution, PR-1046 v2 already approved).
2. *Simulate run step by step* → the single deployment fails at **step 3 of 4** (`VaultAlreadyExists`: soft-deleted `kv-logistics-test` from PR-1035). Partial state is shown: the identity and the plan upgrade finished inside the deployment before the error; the vault, the Function, the Key Vault references and the role assignment did not. The verification diff is not empty. (*Retry* fails the same way; *Redeploy last good* creates a separate request that redeploys the last verified version to the same stack.)
3. *Create v3* → v3 (an out-of-band *warn* step purges the soft-deleted vault, then the same single deployment) is sent for approval.
4. *Approval inbox* → PR-1046 v3 → *Approve v3*.
5. *Execution* → PR-1046 → *Simulate run step by step* → all 5 steps pass → verification empty → **Verified**.
6. *History* → filter "PR-1046": run failed, verification diff, v3 (linked to the failure), approved, verified.

### D. Drift in production (Billing)

1. **Start D** (Approver, Inventory, `app-billing-api-prod`). The drift panel shows `Features__NewInvoiceEngine` changed in the portal by Diego Pérez during break-glass BG-17.
2. *Adopt into template* → a new **Drift adoption** request (PR-1051) is submitted: template v15 records the portal value and is deployed to `stack-billing-prod`, which changes nothing in Azure. Sebastián requested it, so he can't approve it; the two other production approvers must.
3. Role → **Backup approver** (Teams card) → inbox → PR-1051 → *Approve* (1 of 2). Role → **Prod approver** → inbox → PR-1051 → *Approve*.
4. *Execution* → PR-1051 → *Mark as run manually* → verified. The drift flag clears and the BG-17 follow-up closes.
5. *History* → search "BG-17" to follow break-glass → portal change → drift → follow-up closed.

### E. Request that doesn't add up (delete a database)

1. **Start E** (Requester, New request). The message is *Delete the database sqldb-customers from Billing dev.*
2. The assistant says the database belongs to Customers, not Billing, and asks which one is meant. It does not guess.
3. Pick one: it shows resource group, environment, lock and what uses it (inferred, may be incomplete) and asks for confirmation. No request is created.

You can also type your own delete request. A name that matches several environments, or none, also makes it ask. Editing works the same way: for example *Scale asp-billing-dev in Customers* is flagged, and a confirmed edit shows what uses the resource. This check is real logic over the sample inventory, not a script (see [`docs/09-agent-review-rules.md`](../docs/09-agent-review-rules.md) §6).

## Script shape

Every approved script is **one Bicep deployment**, so it is approved and rolled back as a unit (see [`docs/06-deployment-model.md`](../docs/06-deployment-model.md)):

1. `az account set --subscription …` (select subscription)
2. `az deployment group what-if …` (preview)
3. `az stack group create --name stack-<project>-<env> … --action-on-unmanage detachAll --deny-settings-mode none --yes` (the one deployment; `az stack sub create` for the golden path, because the resource group is in the template)
4. `az deployment group what-if …` (verification, must come back empty)

SKUs, storage settings, managed identities, role assignments, Key Vault creation and locks are template parameters or resources, never separate `az` commands. A step outside the deployment appears only when Azure requires it (purging a soft-deleted Key Vault, removing a lock that protects the resource being replaced, deleting something no template manages, Azure DevOps objects); it is marked **Out-of-band**, has a warn or danger tone and says why. Seeded examples: PR-1035 (out-of-band delete), PR-1038 (bad firewall rule as a parameter), PR-1041 (service connection), PR-1046 v3 (vault purge), scenario B v1 (lock removal and an out-of-band delete of a hand-made firewall rule).

## Rules the prototype enforces

- **Requester never approves their own request.**
- **Non-prod:** one approval, by Sebastián Rojo or (covering) Lucía Gómez.
- **Prod:** always two approvals from Sebastián Rojo, Lucía Gómez and Nicolás Vega, never the requester.
- **Requested by the DevOps approver** (Sebastián): in prod, Lucía Gómez and Nicolás Vega; elsewhere, Lucía Gómez.
- **Access requests:** one approval (same requester rule); active until `durationHours` after approval, then shown as expired.
- **New version** resets the request to Draft; approvals of earlier versions no longer apply.
- **Execution:** only manual mode; "Run" (the platform runs the approved script when the approver presses it) is shown disabled as Phase 3. Only the person who approved can press Run.

## Component map (for the Blazor port)

Every screen block carries `data-component="Name"`; each HTML file starts with a comment listing its components. Shared components are render functions in `assets/app.js` (`App.ui.*` and the shell section); page-specific ones are in the page's inline script.

| Component | Page(s) | Purpose |
| --- | --- | --- |
| MainLayout | all | Shell: header, nav, main, footer |
| AppHeader | all | Brand, PendingCounter, RoleSelector, ThemeToggle, Reset demo, avatar |
| PendingCounter | all | Count of items waiting for the current role; links to the first one |
| RoleSelector | all | Switch simulated user/role |
| ThemeToggle | all | Light/dark override of `prefers-color-scheme` |
| NavMenu | all | Grouped links to all screens with pending badges |
| AppFooter | all | Platform boundary line (infrastructure only) and demo clock |
| ToastRegion / TeamsToast | all | Plain toasts and the mock Teams card |
| Modal / BicepViewer / ScriptViewer / ConfirmManualRun | several | Native `<dialog>` wrapper; Bicep template viewer; formatted script (Bash or PowerShell, highlighted, `[DANGER]` / `[CHECK]` / `[OUT-OF-BAND]` markers, copy and download); manual-run confirmation |
| PageHeader | all | Title, subtitle, page actions |
| PlatformStats | Home | Open requests, awaiting decision, drift, orphans |
| PendingWork | Home | What needs the current role |
| DemoScenarios | Home | Starts scenarios A–F |
| QuickActions, ExpiringEnvironments, RecentActivity, HowItWorks | Home | Shortcuts, lifecycle warnings, latest events, principles |
| ProjectForm | New project | The few inputs the golden path needs |
| GoldenPathPreview | New project | Container for the derived stack |
| NamingConvention, ResourceGroupTags, ManagedIdentities, KeyVaultReferences, SqlAuthentication, Monitoring, DevOpsIntegration, ProjectCostEstimate | New project | Derived resources, identities, settings, pipelines, cost |
| AssistantChat, ChatMessage, ChoiceChips | New request | Scripted conversation with the assistant agent |
| ProposalPlaceholder, ProposalHeader | New request | Empty state; title, target, counts, prod banner |
| EnvironmentComparison | New request | Source vs target summary |
| ParameterEditor | New request | Auto-filled parameters, edit form, "edited by you" |
| ScriptPreview | New request | Collapsible ScriptSteps |
| SubmitBar, SubmittedPanel | New request, New project | Submit / save draft; confirmation |
| WhatIfCounts | shared | +create / ~modify / −delete / !replace counters |
| WhatIfSummary, WhatIfTable | shared | What-if card; table with Delete/Replace rows in red |
| ScriptSteps, ScriptShape | shared | Numbered command + plain-language explanation; warn/danger tones; *Out-of-band* badge; one line under the script: one deployment, how many out-of-band steps |
| ApprovalOverview | Inbox | One-line risk summary: environment, changes, deletes/replaces, policy, reviewer, cost (`assets/change-map.js`) |
| ChangeMap, ChangeMapNode, NodeDetail | Inbox | Interactive diagram of the target environment: resources by role, colored by change, connections as lines; hover highlights neighbors, click shows before → after; "Today / After approval" and "Only changes" |
| CostChart | Inbox | Today vs after-approval monthly cost and project forecast vs budget, as bars |
| ReviewerPanel | Inbox | Traffic light and findings for a version |
| PolicyCheck | Inbox | Azure Policy results (Passes / Blocks / Note) |
| CostCard | shared | Cost before/after, project forecast vs budget bar, breakdown |
| ClonePlan | shared | Secrets, identities, network, locks, data lines |
| VersionSelector | Inbox, My requests | Version chips; view superseded versions |
| ApprovalRequirements | Inbox, My requests | Required approval slots and who filled them |
| Timeline | Inbox, My requests | Request events with comments highlighted |
| PendingList, PendingListItem, TypeFilter | Inbox | Pending items with age, reviewer signal, "Needs you" |
| RequestHeader, ProductionBanner | Inbox | Request summary; prod locks and approval rule |
| DecisionPanel, ExecutionModeSelector | Inbox, Execution | Approve / Request changes / Reject / Comment / View Bicep / View or copy script; manual vs Phase 3 Run and Approve and run |
| AccessRequestDetail | Inbox | Access request detail |
| AskReviewer | Inbox | Scripted Q&A with suggested questions |
| RequestList, StatusFilter, ScopeToggle, RequestListItem | My requests | List by status, mine/everyone |
| RequestDetailHeader, ApproverFeedback, RequesterActions, VersionDiff, ApprovalStatus | My requests | Detail, approver comment, create/resubmit version, v(n-1)→v(n) changes |
| RunList, RunListItem, RunHeader, RunControls | Execution | Runs grouped by state; copy / simulate / mark as run |
| StepRunner | Execution | Per-step status (not run, running, done, failed) |
| FailurePanel, PartialState, RecoveryOptions | Execution | Error, why, applied vs not applied inside the failed deployment, Retry / Fix as new version / Redeploy last good |
| VerificationPanel | Execution | Post-run what-if: empty or diff table |
| RunHistory | Execution | Attempts per version |
| AuditFilters, AuditTable, AuditRow, RelatedEventLinks | History | Filterable audit log with links between related events |
| InventorySummary, InventoryTree, TreeNode | Inventory | Counts; subscription → RG → resource tree with flags |
| ResourceDetail, ResourceGroupDetail, TagList, ConnectionList | Inventory | Resource/RG details, tags, uses / used by |
| DriftPanel | Inventory | Template vs actual, who and how; Adopt / Revert |
| OrphanPanel, OrphanedResources | Inventory | Resources without owner tag; assign owner / request deletion |
| ExpiringEnvironments | Inventory | Extend 30 days / request deletion |
| ComparePicker, DiffSummary, DiffFilter, DiffTable, MakeEqualBar | Compare | Environment diff and "Make equal" |
| RequestAccessForm, AccessList, AccessExpiry | Access requests | Role request, list, PIM-style countdown |
| BreakGlassPanel, BreakGlassFollowUps | Access requests | Emergency elevation and its mandatory follow-up |
| PolicyTable, ComplianceBar, BudgetList, BudgetRow | Policies & budgets | Read-only guardrails |

## Data shape (`assets/data.js`)

`window.DEVOPS_SEED` is one JSON-shaped object. Names are the DTOs the backend would return.

```text
meta            { now, tenant, devopsOrg, seq { request, access, event, breakGlass } }
users[]         { id, name, initials, upn, title, system? }
roles[]         { key: requester|approver|backup, label, userId }
subscriptions[] { id, name, shortId }
resourceGroups[]{ name, subscriptionId, environmentId: null, note }      // RGs not linked to a project
projects[]      { id, name, code, ownerId, costCenter, status: Active|Proposed, devopsProject, budgetId }
environments[]  { id, projectId, name: dev|test|prod, subscriptionId, resourceGroup, region,
                  isProduction, expiresAt, ownerId, locks[] { name, level, scope } }
resources[]     { id, environmentId, resourceGroup, logicalKey, name, type, sku, config, managedBy: platform|portal,
                  lock?, tags { owner, cost-center, expires, environment }, connections[] { to, kind },
                  settings?, drift? { status, detectedAt, detectedBy, changedBy, changedAt, via, breakGlassId,
                  eventIds[], template, changes[] { property, templateValue, actualValue } } }
pricing         { appServicePlan{sku:usd}, sqlDatabase{...}, functionPlan{...} }
budgets[]       { id, projectId, monthly, spentToDate, forecast, alerts[] }
policies[]      { id, name, effect, scope, description, compliant, nonCompliant }
requests[]      { id, type: InfraChange|NewProject|DriftAdoption|DriftRevert|Rollback|EnvironmentDelete|ResourceDelete,
                  projectId, title, sourceEnvironmentId, targetEnvironmentId, requesterId,
                  status: Draft|InReview|ChangesRequested|Approved|Running|Failed|Executed|Verified|Rejected|Withdrawn,
                  createdAt, submittedAt, currentVersion, blueprint, links?,
                  versions[]  { no, createdAt, createdBy, variant?, reason, template, params,
                                whatIf[] { resource, type, change: Create|Modify|Delete|Replace|NoChange, detail },
                                steps[] { command, explanation, tone?: warn|danger, outOfBand? },
                                reviewer { level: green|yellow|red, summary, findings[] { level, title, detail } },
                                policy[] { rule, result: Pass|Block|Warn, detail },
                                cost { currentMonthly, newMonthly? | fixed + components[] { label, param, table, multiplier? } },
                                clonePlan[] { kind, text }, bicep[] (lines),
                                failure? { step, code, message, cause, note?, created[], notCreated[], verificationDiff[] } },
                  decisions[] { versionNo, userId, decision: Approved|Rejected|ChangesRequested|Comment, slot?, mode?, at, comment },
                  reviewerChat[] { q, a, userId, at, versionNo },
                  runs[]      { versionNo, mode, attempt, status, startedAt, finishedAt, steps[] (status per step),
                                failedStep, error, verification { status: NotRun|Running|Empty|Diff, at, diff[] } } }
accessRequests[]{ id (AR-* or BG-*), requesterId, resourceGroup, projectId, role, durationHours, justification,
                  status: Pending|Active|Expired|Rejected, requestedAt, decidedBy, decidedAt, activatedAt, expiresAt,
                  breakGlass, incident?, followUp? { status, dueAt, task, resourceId }, decisions[] }
events[]        { id, at, type, actorId, projectId, requestId?, accessId?, environmentId?, resourceId?, versionNo?,
                  summary, comment?, related[] (event ids) }
blueprints{}    proposal templates the scripted assistant instantiates: { type, projectId, source/target env, title,
                  template, defaultParams, editableParams[], initial, next{variant→variant}, comparison[],
                  variants{ key: { reason, paramsPatch?, whatIf, steps, reviewer, policy, cost?, failure? } },
                  cost, clonePlan, bicep, qa[] }
assistantFlows{}scripted chats: { blueprint, label, hint, keywords, userOpening, turns[] { say, reveal, choices[] { label, set?, user, reply? }, ready? } }
reviewerQa[]    generic scripted answers { match[], a }
goldenPath      { defaults, regions, costCenters, naming[], identities[], kvRefs[], pipelines[], monthlyCost[] }
```

Strings in blueprints may contain `{{param}}` placeholders, filled from a version's `params` when a version is instantiated. At runtime `app.js` adds `ui.role` and `notifications[]` to the session state.

## Limits

- Scripted chat covers three requests: Billing dev → test, Customers test → prod, and a Function in Billing dev. "Make equal" on Compare is enabled only for those pairs.
- Apart from the delete-database check, free text in the chats only matches keywords; otherwise the assistant asks you to use the suggested answers.
- Clipboard copy may be blocked on `file://` by some browsers; the action is still recorded in history.
