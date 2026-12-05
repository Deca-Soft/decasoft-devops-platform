# Feasibility validation

> **Historical.** Written before the code it describes, and kept as a record. The current picture is in [00-overview.md](00-overview.md).

Date: 2026-12-04 · Status: revised after two independent reviews (see Revision history), validated against documentation and a local compile check · Scope: every row of [07-feature-catalog.md](07-feature-catalog.md), plus the claims in [05](05-what-if-noise.md), [06](06-deployment-model.md) and [../prototype/README.md](../prototype/README.md) · This work changed no other document. Docs 05, 06, 07 and the prototype were edited by another session after the first version; the corrections table reflects their state at revision time.

## Bottom line

**The platform can be built with .NET 10 (Blazor) and Azure, but not exactly as the prototype and docs describe it.** The SDKs exist and compile. The problems are in how Azure behaves. These shape the design:

| # | Finding | Effect |
| --- | --- | --- |
| B1 | By default what-if requires **write** permission on the resources in the template. A no-write WhatIf role fails at the default level. | Use validation level `ProviderNoRbac` (already noted in 05 and 07) |
| B2 | ARM what-if has **no `Replace`** change type, and `az deployment group what-if` (incremental) never reports a resource as **Delete** or **Detach**. | The prototype's red rows and script steps 2 and 4 are wrong as written |
| B3 | Redeploying an existing resource **reapplies all its properties**. A template that lists only some app settings or site settings can wipe the rest. | Adopting hand-made resources is the riskiest operation in the product |
| B4 | App settings, and the connections and drift that depend on them, cannot be read with `Reader`. Resource Graph change history **does not cover App Service configuration changes**. | Demo scenario D (portal change to an app setting) is not detectable the planned way |
| B5 | `Contributor` **cannot create locks or role assignments**. The golden path also needs subscription-scope deployment rights. | The executor needs custom and constrained roles |
| B6 | A `CanNotDelete` lock on a resource group **blocks automatic cleanup of deployment history** (800 limit). | Locked prod groups will eventually fail to deploy |
| B7 | A soft-deleted vault with purge protection (planned as mandatory in prod) **cannot be purged**. | For protected vaults: recover (it returns the old settings and secrets) or use a new name |
| B8 | What-if **does not expand `templateLink`** nested deployments, so an AI-generated template can hide resources from the approver. | A deterministic template policy gate is mandatory |
| B9 | The two-person prod rule does not hold. A prod request by Lucía **can never be approved**; any request by Sebastián gets **one** approval (Lucía), prod included. | A third eligible prod approver, and two approvals whoever requests |

## Method and limits

- **Documentation:** each external API was checked on Microsoft Learn (links in the tables).
- **Compile check:** a scratch .NET 10 console app (SDK 10.0.402), outside this repository, referenced the packages below, built with 0 warnings and 0 errors, and was inspected by reflection. It also compiled a small Bicep file twice through `Azure.Bicep.RpcClient` with identical output hashes.
- **Reviews:** two independent reviews checked the first version; their main findings were re-verified before being applied.
- **Live calls:** only the public Retail Prices API (no authentication). **Nothing was deployed, and no what-if, policy, PIM or cost call was run against a tenant.** Items that need that are marked **Unproven** and listed as spikes.

| Package | Version | Confirmed by reflection |
| --- | --- | --- |
| `Azure.Identity` | 1.21.0 | builds |
| `Azure.ResourceManager.Resources` | 1.12.0 | resource groups and subscriptions. Its deployment, what-if, template hash and decompile members are **`[Obsolete]`**; do not use them |
| `Azure.ResourceManager.Resources.Deployments` | 1.0.0 | **the package to use:** `WhatIfAsync`, `ValidationLevel` (incl. `ProviderNoRbac`), `GetDeploymentOperationsAsync`, `CalculateDeploymentTemplateHashAsync` |
| `Azure.ResourceManager.Resources.DeploymentStacks` | 1.0.1 | stack what-if result resource (`CreateOrUpdateAsync`), change types incl. `Delete` and `Detach`, certainty `Definite`/`Potential` |
| `Azure.ResourceManager.ResourceGraph` | 1.1.1 | `GetResourcesAsync` |
| `Azure.ResourceManager.PolicyInsights` | 1.3.0 | `CheckPolicyRestrictionsAsync` |
| `Azure.ResourceManager.CostManagement` / `.Consumption` | 1.0.3 / 1.1.0 | `UsageForecastAsync`, `GetConsumptionBudgets` |
| `Azure.ResourceManager.AppService` | 1.5.0 | `GetApplicationSettingsAsync`; Key Vault reference status through `WebSiteResource.GetSiteConfigAppsettings()` (`ApiKeyVaultReferenceData`) |
| `Azure.ResourceManager.Authorization` | 1.1.7 | `RoleAssignmentScheduleRequest*`, role assignment `ConditionVersion`, PIM approval **policy** types; **no** approve/deny decision call found |
| `Azure.ResourceManager.Resources.Bicep` | 1.0.0 | `BicepDecompileAsync` |
| `Azure.Bicep.RpcClient` | 0.49.2 | `Compile`, `CompileParams`, `GetSnapshot` (`DownloadAndInitialize` and `InitializeFromPath` are obsolete; use `Initialize`) |
| `Microsoft.Agents.AI` / `Microsoft.Extensions.AI` | 1.28.0 / 11.0.1 | builds |

Local tooling: Azure CLI 2.85.0 and Bicep 0.47.16. This CLI **does not recognize `az stack-whatif`**; it was added in **Azure CLI 2.89.0** ([release notes](https://learn.microsoft.com/cli/azure/release-notes-azure-cli)).

## Summary table

Verdicts: **Works** = documented and the SDK exists · **Partial** = works with limits or extra logic · **Fails** = does not work as written · **Unproven** = needs a spike in a real tenant · **Own logic** = no Azure dependency to validate.

### 0. Platform foundations

| Feature | Verdict | Reason | Alternative | Source |
| --- | --- | --- | --- | --- |
| App: .NET 10, Blazor, Clean Architecture | Works | Packages build on .NET 10. In Blazor Server the identity lives as long as the circuit; default revalidation is 30 minutes | Re-check roles server-side at every decision | [Blazor security](https://learn.microsoft.com/aspnet/core/blazor/security/) |
| Data: Azure SQL, append-only audit | Works | Append-only ledger tables block updates and deletes; ledger is tamper-evident, not tamper-proof | Ledger plus automatic digests in immutable storage with a locked policy | [Ledger](https://learn.microsoft.com/sql/relational-databases/security/ledger/ledger-overview), [digests](https://learn.microsoft.com/sql/relational-databases/security/ledger/ledger-digest-management) |
| Sign-in: Entra ID with app roles | Works | App roles arrive in the `roles` claim | Assign roles to users or groups (check group licensing) | [App roles](https://learn.microsoft.com/entra/identity-platform/howto-add-app-roles-in-apps) |
| Azure access with `DefaultAzureCredential`, separate identities | Partial | Microsoft advises a deterministic credential in production. Our assessment: separate identities on one host do not isolate them, because code in that process can use any identity assigned to the host | `ManagedIdentityCredential` with explicit client ID; executor in its own process and host | [Credential guidance](https://learn.microsoft.com/dotnet/azure/sdk/authentication/best-practices) |
| IaC: Bicep compiled by the CLI as a process | Works (better option exists) | `Azure.Bicep.RpcClient` is an official .NET client over the CLI's JSON-RPC | Use it, pin the version, ship the binary in the image and call `Initialize` with `ExistingCliPath` (no download at runtime) | [Bicep JSON-RPC](https://learn.microsoft.com/azure/azure-resource-manager/bicep/bicep-cli-jsonrpc) |
| AI: Foundry / Azure OpenAI / Claude through Foundry | Partial | Claude needs a paid subscription and an Azure Marketplace subscription; it is a non-Microsoft product, and one hosting option runs **outside Azure** | Choose "Hosted on Azure" to respect "all on Azure"; confirm region, data residency of the deployment type and terms. Foundry has no built-in content filtering for Claude, so the app must add it | [Claude in Foundry](https://learn.microsoft.com/azure/foundry/foundry-models/concepts/claude-models), [prerequisites](https://learn.microsoft.com/azure/foundry/foundry-models/how-to/use-foundry-models-claude) |

### 1. Inventory explorer

| Feature | Verdict | Reason | Alternative | Source |
| --- | --- | --- | --- | --- |
| List subscriptions, RGs, resources | Works | 1,000 rows per page (use the skip token); quota example is 15 queries per 5 s per user | Group queries, honor quota headers, cache | [Throttling](https://learn.microsoft.com/azure/governance/resource-graph/concepts/guidance-for-throttled-requests) |
| Resource detail (SKU, config, tags) | Partial | `Reader` grants only `*/read`; app settings and connection strings need `config/list/action` | Show names only from a redacting collector (see S3) | [Reader](https://learn.microsoft.com/azure/role-based-access-control/built-in-roles/general), [Web permissions](https://learn.microsoft.com/azure/role-based-access-control/permissions/web-and-mobile#microsoftweb) |
| Connections between resources | Partial | No API states "A uses B". `serverFarmId`, private endpoints and role assignments are readable; app-setting based links are not with `Reader`, and listing settings returns values | (a) Key Vault reference status is in the SDK (`GetSiteConfigAppsettings()`); spike which permission it needs and what it returns; (b) redacting collector; (c) declare connections in the template once adopted. Label edges "inferred" or "declared" | [Key Vault references](https://learn.microsoft.com/azure/app-service/app-service-key-vault-references), [Web permissions](https://learn.microsoft.com/azure/role-based-access-control/permissions/web-and-mobile#microsoftweb) |
| Orphaned resources (no owner tag) | Works | Plain Resource Graph query | Also treat "owner tag points to a disabled user" as orphaned | [Resource Graph](https://learn.microsoft.com/azure/governance/resource-graph/overview) |
| Expiring environments | Partial | The query works; Azure Policy can require the tag but nothing expires or deletes anything | Platform scheduled job plus a delete request with approval | [Policy effects](https://learn.microsoft.com/azure/governance/policy/concepts/effect-basics) |

### 2. Requests and the assistant agent

| Feature | Verdict | Reason | Alternative | Source |
| --- | --- | --- | --- | --- |
| Chat request in plain words | Works, with security controls | Indirect prompt injection should be assumed to happen | See S4 | [Indirect injection](https://learn.microsoft.com/security/zero-trust/sfi/defend-indirect-prompt-injection) |
| Compare two environments | Partial | Needs our own logical-name mapping; secrets and some settings are not visible | Human-confirmed mapping stored in SQL; mark "not compared" explicitly | [Resource Graph](https://learn.microsoft.com/azure/governance/resource-graph/overview) |
| Generate Bicep from existing resources | **Partial, high risk** | Export "is not guaranteed to succeed" and "is not a reliable way" to make production templates; 200-resource limit; secrets and some parameters missing | Hand-written golden-path modules (or Azure Verified Modules, not validated here) filled from inventory; use export only as a hint. Require an empty-diff adoption (B3) before any change | [Export limits](https://learn.microsoft.com/azure/azure-resource-manager/templates/export-template-portal), [decompile](https://learn.microsoft.com/azure/azure-resource-manager/bicep/decompile) |
| Auto-filled parameters | Partial | An LLM can fill wrong values with confidence | Typed parameter schema, allow-lists, deterministic validation, show provenance per value | Own logic |
| Clone plan: new secrets and identities, no data | Partial | Infrastructure works. A secret generated in the template (for example `newGuid()`) changes on every redeploy, and what-if does not evaluate it | Create secrets once, outside the template (Out-of-band, by a person or a rotation job); the template only references them | [Unevaluated expressions](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deploy-what-if#unevaluated-expressions) |
| Golden path: new project | Partial | A template that creates the resource group deploys at subscription scope, which "scoped to target RGs" does not cover. Role assignments and locks need extra roles | A separate provisioning identity with a narrow custom role at subscription scope, or create empty RGs in a first, separately approved step | [Stacks](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks), [locks](https://learn.microsoft.com/azure/azure-resource-manager/management/lock-resources#who-can-create-or-delete-locks) |

### 3. Preview and checks before approval

| Feature | Verdict | Reason | Alternative | Source |
| --- | --- | --- | --- | --- |
| What-if preview with a no-write role | **Fails as written** (original 07; since corrected there) | Default validation needs the same permissions as deploying | `validationLevel: ProviderNoRbac`, role = Reader + `Microsoft.Resources/deployments/validate/action` + `.../whatIf/action`. Confirm the exact action list in a spike | [What-if permissions](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deploy-what-if#prerequisites) |
| ...showing create / modify / delete / replace | **Fails as written** (original 07 and prototype; 07 since corrected) | The SDK's resource change types are Create, Delete, Deploy, Ignore, Modify, NoChange, Unsupported (`NoEffect` is a property-level type). No Replace. A resource shows as Delete only in complete mode, which is being phased out in favor of stacks | **Stack what-if** for Delete/Detach; our own immutable-property rules to flag "needs re-creation" (ARM fails on a changed location or type, it does not replace) | [Change types](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deploy-what-if#change-types), [deployment modes](https://learn.microsoft.com/azure/azure-resource-manager/templates/deployment-modes), [stack what-if](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks-what-if) |
| What-if completeness | Partial | Expansion limits and short-circuiting can leave resources out; `reference()`, secure values and resource functions are not evaluated; `templateLink` is not expanded | Treat Unsupported, Ignore and any diagnostic as "not previewed" in red; forbid `templateLink` | [What-if limits](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deploy-what-if#limitations) |
| Preview cleanup by the assistant | Partial | Making noisy properties explicit **changes the template**, and so what will be applied | Run it before the version is frozen and reviewed; show the template diff; never after approval | Own logic |
| Noise filter and rules | Partial | Hiding `Ignore` is unsafe: it is also what you get when expansion limits are reached. Stacks now filter noise themselves, but only with a baseline (stack created or updated since 2026-08-13) | Use stack what-if first, our rules second. Never auto-hide `Ignore`, `Unsupported`, Delete or Detach | [Noise reduction](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks-what-if-noise-reduction) |
| Azure Policy check before deploy | Partial / Unproven | The API evaluates one (possibly partial) resource and reports Deny, Required, Removed and optionally Audit. Values only known at deploy time cannot be evaluated; coverage of `modify` and `*IfNotExists` for our policies is unproven. Preflight is best effort | Run what-if/validate (preflight, best effort) **and** the restrictions check per compiled resource; present as "predicted", Azure remains the enforcement. The limits on deploy-time values are our inference | [Check restrictions](https://learn.microsoft.com/rest/api/policyinsights/policy-restrictions/check-at-resource-group-scope), [preflight](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deploy-preflight) |
| Reviewer agent (traffic light) | Works as advice only | A second LLM reading the same untrusted data can be injected too | Deterministic findings set the minimum color; the agent can only raise it | [Indirect injection](https://learn.microsoft.com/security/zero-trust/sfi/defend-indirect-prompt-injection) |
| Change map (diagram) | Partial | Depends on inferred connections and what-if completeness | Draw inferred edges differently; show "unknown" nodes | Own logic |
| Cost estimate before approval | Partial | The API is public, 1,000 records per page, retail USD without discounts. A live query for App Service S1 in `brazilsouth` returned two rows (Windows and Linux), so SKU-to-meter mapping needs product rules. Consumption services need usage assumptions | Curated meter map per allowed SKU; show a range and assumptions; reconcile monthly with actuals | [Retail Prices](https://learn.microsoft.com/rest/api/cost-management/retail-prices/azure-retail-prices) |
| Budget comparison and forecast | Partial / Unproven | Cost data arrives in 8 to 24 h; budgets are evaluated every 24 h. Forecast API availability for the current offer type is unproven | Read budget spend and forecast; show "as of"; fall back to our own run-rate | [Budgets](https://learn.microsoft.com/azure/cost-management-billing/costs/tutorial-acm-create-budgets) |

### 4. Approval

| Feature | Verdict | Reason | Alternative | Source |
| --- | --- | --- | --- | --- |
| Requester cannot approve own request | Own logic | A table check constraint cannot see the request row by itself; UI and circuit claims can be stale | Single server-side service plus a stored procedure or trigger that compares requester and approver object IDs; app identity has no direct insert on approvals | [Blazor security](https://learn.microsoft.com/aspnet/core/blazor/security/) |
| Prod needs two approvals; backup approver | **Fails as written** | With two approvers, a prod request by Lucía cannot be approved, and any request by Sebastián needs only Lucía (B9; scenario D) | Add a third prod approver; require two approvals in prod whoever requests | Own logic (`approvalPlan` in `prototype/assets/app.js`) |
| New version voids previous approvals (hash) | Partial | ARM's template hash covers the template, not parameters, scope or stack flags | Hash a canonical bundle: compiled ARM JSON + resolved parameters + scope + stack name + `actionOnUnmanage` + deny settings + Bicep version + pinned modules | [Template hash property](https://learn.microsoft.com/javascript/api/@azure/arm-resourcesdeployments/deploymentpropertiesextended), compile check; what ARM normalizes needs a spike |
| Teams notifications | Works for notify only | Office 365 connectors **were retired in May 2026** (not "retiring"). Workflows are owned by users and can become orphaned; MessageCard action buttons do not work | Workflows webhook with a deep link into the app and co-owners; a bot if proactive, richer messages are needed. **No approve button in the card** | [Teams webhooks](https://learn.microsoft.com/microsoftteams/platform/webhooks-and-connectors/how-to/add-incoming-webhook), [workflow ownership](https://learn.microsoft.com/microsoftteams/m365-custom-connectors) |
| View / copy / download script | Partial | A copy can be edited, and a script that compiles `.bicep` on the operator's machine may not match the approved JSON (local Bicep here is 0.47.16, the tested library 0.49.2) | Deploy the **compiled JSON** and parameter file; script verifies their SHA-256 before running; escape every interpolated value | [Bicep JSON-RPC](https://learn.microsoft.com/azure/azure-resource-manager/bicep/bicep-cli-jsonrpc) |

### 5. Execution and verification

| Feature | Verdict | Reason | Alternative | Source |
| --- | --- | --- | --- | --- |
| Manual mode, platform reads the result | Partial | Cannot prove what was run; the operator also needs standing write access | Compare the resulting deployment's template hash with `calculateTemplateHash` of the approved JSON, compare parameters, then stack what-if. Activate the operator's role through PIM. Whether stack-created deployments expose the hash is a spike | [Template hash property](https://learn.microsoft.com/javascript/api/@azure/arm-resourcesdeployments/deploymentpropertiesextended), compile check |
| Platform run (on **Run**) with a scoped executor | Partial | `Contributor` excludes `Microsoft.Authorization/*/Write`: no role assignments, no locks. Its `*` actions imply it can read keys and app settings and run deployment scripts | Custom executor role with explicit resource types; RBAC Administrator with conditions on assignable roles and principal types; a custom role for `locks/*` | [Contributor NotActions](https://learn.microsoft.com/azure/role-based-access-control/role-definitions-list#azure-cli), [constrained delegation](https://learn.microsoft.com/azure/role-based-access-control/delegate-role-assignments-examples), [locks](https://learn.microsoft.com/azure/azure-resource-manager/management/lock-resources#who-can-create-or-delete-locks) |
| Atomicity / rollback | **Partial** | Not atomic. By our reading of `detachAll`, redeploying the previous version leaves behind anything the failed version added. Stacks cannot delete Key Vault secrets and do not manage implicitly created resources | Say "one approved deployment unit", not "atomic"; per-request rollback plan; never promise data rollback | [Stack known issues](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks-known-issues) |
| Step-by-step progress | Works | Per resource operation, not per script line | Show the 4 script steps as phases, resource operations inside the deploy phase | Compile check (`GetDeploymentOperationsAsync`) |
| Verification: what-if must be empty | **Fails as written** | An unmodified file "isn't guaranteed to report no changes"; plain what-if cannot see detaches. The stack noise baseline is taken right after deployment and removes what stays identical, so it can **hide a value the deployment did not actually apply** | Verify live values against the approved template (plain what-if or resource reads), plus stack what-if for detaches and later changes. "Verified" = no unexplained differences, with accepted noise rules listed | [Noise reduction](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks-what-if-noise-reduction) |
| Failure handling (retry / new version / redeploy) | Partial | Works as a workflow. A stack can report out-of-sync | Never script `--bypass-stack-out-of-sync-error`; require review | [Stacks](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks) |

### 6. Steps outside the deployment

| Feature | Verdict | Reason | Alternative | Source |
| --- | --- | --- | --- | --- |
| Purge a soft-deleted Key Vault | **Fails when purge protection is on** | Nobody, including Microsoft, can purge before retention ends. Recovery does not restore role assignments or Event Grid subscriptions | A one-off recover request (`createMode: 'recover'`): the vault returns with its old properties and secrets, so apply settings and role assignments in a following deployment and rotate secrets. Or use a new name. Purge stays valid without protection | [Recover mode](https://learn.microsoft.com/azure/key-vault/general/troubleshoot-azure-policy-for-key-vault), [Recovery](https://learn.microsoft.com/azure/key-vault/general/key-vault-recovery), [soft delete](https://learn.microsoft.com/azure/key-vault/general/soft-delete-overview) |
| Remove a blocking resource lock | Works | Needs `locks/delete`; leaves a window without protection | Two-person step; the same run restores the lock even on failure | [Locks](https://learn.microsoft.com/azure/azure-resource-manager/management/lock-resources) |
| Azure DevOps service connection | Works, not validated end to end | Workload identity federation and Entra tokens for service principals and managed identities are supported; no PAT needed. The exact create-connection REST call was not tested | Separate automation identity with Entra auth; avoid PATs | [Workload identity](https://learn.microsoft.com/azure/devops/pipelines/release/configure-workload-identity), [identities in Azure DevOps](https://learn.microsoft.com/azure/devops/integrate/get-started/authentication/service-principal-managed-identity) |

### 7. Access and emergency

| Feature | Verdict | Reason | Alternative | Source |
| --- | --- | --- | --- | --- |
| Time-bound access requests (PIM) | Partial, licensing | Needs Entra ID P2 or ID Governance for people with eligible or time-bound assignments **and for approvers**. The SDK has approval policy types; approving or denying through ARM is a preview API with no .NET call found | Let PIM own approval and the app link to it. Without licenses: the platform grants and removes assignments itself (needs a constrained RBAC identity and a monitored removal job) | [PIM licensing](https://learn.microsoft.com/entra/id-governance/licensing-fundamentals#privileged-identity-management), [PIM approval API](https://learn.microsoft.com/entra/id-governance/privileged-identity-management/pim-resource-roles-approval-workflow) |
| Break-glass elevation | Partial | Emergency accounts must also use MFA | Two cloud-only accounts with FIDO2, outside blocking Conditional Access, alert on every sign-in, usable if the platform is down | [Emergency accounts](https://learn.microsoft.com/entra/identity/role-based-access-control/security-emergency-access), [mandatory MFA](https://learn.microsoft.com/entra/identity/authentication/concept-mandatory-multifactor-authentication) |
| Drift detection (what changed, who) | **Partial** | Changes are queryable for 14 days, and Change Analysis does **not** cover App Service file and configuration changes or data-plane changes | Scheduled stack what-if for "what"; Activity log (90 days, export it) for "who"; periodic hashed snapshot of app setting names and values by the redacting collector | [Change Analysis](https://learn.microsoft.com/azure/governance/resource-graph/changes/resource-graph-changes), [activity log](https://learn.microsoft.com/azure/azure-monitor/fundamentals/activity-log) |

### 8. Governance and tiers

| Feature | Verdict | Reason | Alternative | Source |
| --- | --- | --- | --- | --- |
| Default tiers per environment | Works | Template parameters | Enforce the same limits with Policy | Own logic |
| Allowed SKUs / regions / mandatory tags | Works | A new assignment takes about 5 minutes to apply; compliance results lag | Test with enforcement disabled first | [Evaluation triggers](https://learn.microsoft.com/azure/governance/policy/how-to/get-compliance-data#evaluation-triggers) |
| Free-first dev (F1, SQL free offer) | Partial | App Service private endpoints start at Basic. SQL free offer auto-pauses after 15 idle minutes; with auto-pause on limit it is unavailable until next month; short backup retention; new databases only | Exempt dev explicitly in Policy or use B1; connection retries; never use the free offer for the platform's own audit database | [Private endpoints](https://learn.microsoft.com/azure/app-service/overview-private-endpoint), [SQL free tier](https://learn.microsoft.com/azure/azure-sql/database/free-tier), [FAQ](https://learn.microsoft.com/azure/azure-sql/database/free-tier-faq) |
| Budgets and alerts | Works | Alerts only; consumption is not stopped | Action group automation with its own approval rules if needed | [Budgets](https://learn.microsoft.com/azure/cost-management-billing/costs/tutorial-acm-create-budgets) |

### 9. Security model

| Topic | Verdict | Reason | Alternative | Source |
| --- | --- | --- | --- | --- |
| Identities (Reader, WhatIf, Executor) | Partial | Sound split, but WhatIf needs `ProviderNoRbac`, stack what-if needs `deploymentStacksWhatIfResults/write`, and one host holding all identities removes the split | S1 | [Stack what-if](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks-what-if) |
| Least privilege for executor | Partial | See section 5 | S2 | [Constrained delegation](https://learn.microsoft.com/azure/role-based-access-control/delegate-role-assignments-portal) |
| Secrets: platform never reads values | **Fails if app settings are managed or inferred** | Listing or safely redeploying settings requires reading them; `Contributor` can read them anyway | S3 | [Web permissions](https://learn.microsoft.com/azure/role-based-access-control/permissions/web-and-mobile#microsoftweb) |
| AI safety | Partial | Allow-listed tools are necessary but not sufficient: the model's **output** (the template) is the attack path | S4 | [Prompt Shields](https://learn.microsoft.com/azure/ai-services/content-safety/concepts/jailbreak-detection) |
| Approval integrity | Partial | See hash and manual mode | S5 | Compile check |
| Audit | Works with ledger | "No update/delete for the app identity" alone does not stop an administrator | S6 | [Ledger](https://learn.microsoft.com/sql/relational-databases/security/ledger/ledger-overview) |
| App security (Entra, roles, antiforgery, private endpoints) | Works | Blazor forms include antiforgery tokens; interactive circuits keep identity until revalidation | Short revalidation, server-side checks | [Blazor security](https://learn.microsoft.com/aspnet/core/blazor/security/) |
| Production (locks, two approvals, break-glass, manual) | Partial | B6 (locks vs. history) and B9 (approval rule: deadlock or single approval) | Lock critical resources instead of the whole group, or add a monitored history cleanup; third approver | [History limit](https://learn.microsoft.com/azure/azure-resource-manager/troubleshooting/deployment-quota-exceeded) |

## The problems that need design work

### Preview and verification (B1, B2)

- Run previews with `ProviderNoRbac` (Azure CLI 2.76+). It still checks read permission on each resource. The preview then no longer proves the executor is allowed to deploy; check that separately.
- Deployment stack what-if exists, in the .NET SDK too (API version `2025-07-01`). Unlike deployment what-if it **creates a result resource** (800 per scope, auto-deleted), so the identity needs write on that type. Run it from a platform service, never as an agent tool. The docs disagree on retention: the [concept page](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks-what-if) says 1 to 3 hours, the [CLI reference](https://learn.microsoft.com/cli/azure/stack-whatif/group) says 1 to 30 days. Store our own copy of every result. Results hold the template and parameters ([resource schema](https://learn.microsoft.com/azure/templates/microsoft.resources/deploymentstackswhatifresults)); our assessment is that read access on the scope exposes them, so the no-secrets rule applies to previews too.
- A stack only deletes or detaches **what it already manages**. "Make test match prod exactly" cannot remove a hand-made firewall rule through the deployment. It is an explicit out-of-band delete. This also affects demo scenario B (Replace of the database, Delete of a rule).
- Live state can change between approval and execution. Re-run the preview immediately before executing and abort if it differs from the approved one.

### Adopting hand-made resources (B3)

In incremental mode "all properties are reapplied"; omitted ones are reset to defaults, with special care needed for web app site configuration and subnets ([deployment modes](https://learn.microsoft.com/azure/azure-resource-manager/templates/deployment-modes#incremental-mode)). App settings behave as a whole collection (the [App Service docs](https://learn.microsoft.com/azure/app-service/configure-common#configure-app-settings) state it for the PowerShell cmdlet; confirm the template behavior in spike 1).

Required adoption gate, per environment:

1. Build the template for the current state.
2. Preview until there are no unexplained property changes, with app setting **names** compared before and after.
3. Approve and run that no-op adoption deployment as its own request.
4. Only then allow change requests.

Until app settings can be handled safely, keep them **out of the template** for adopted apps and say so in the UI.

### Locks and history (B6)

A `CanNotDelete` lock on the resource group prevents the automatic deletion of deployment history, and what-if and validate also count toward the cleanup trigger ([automatic deletions](https://learn.microsoft.com/azure/azure-resource-manager/templates/deployment-history-deletions)). The platform previews often, so this matters. Cleanup also needs `Microsoft.Resources/deployments/delete` on the deploying identity, which a read-only preview identity lacks. Stack what-if results do not consume deployment history.

## Security review

### S1. Identities

- Separate **hosts**, not only separate identities: web app and agents (no Azure write), preview worker, executor (for example a queue-triggered job with no inbound endpoint).
- The LLM never holds a token. Tools are C# methods that return curated, redacted DTOs, never raw ARM JSON. `Reader` can already see deployment history and resource properties that may contain secrets.
- Use `ManagedIdentityCredential` in production.

### S2. Least privilege

- Executor: custom role limited to the resource types of the golden path; RBAC Administrator with a condition listing assignable roles and principal types; `locks/*` only if the platform manages locks; no Owner, no User Access Administrator.
- Assigning those roles is itself a privileged, manual, audited setup step.
- Include `Microsoft.Resources/deployments/delete` so deployment history can be cleaned up.
- Subscription-scope rights for the golden path belong to a different identity.

### S3. Secrets

- Rule to adopt: secret values live in Key Vault; app settings hold references; templates never contain or generate secret values.
- Hand-made estates will have plain-text values. A **redacting collector**, a small separate service with `config/list/action`, returns names, "is Key Vault reference" and a keyed hash (HMAC with a key it alone holds) for change detection. It logs nothing else and no LLM can call it directly.
- Scan chat text, parameters and templates for secrets before storing or sending them to a model. An append-only audit table cannot be cleaned afterwards.

### S4. Prompt injection

Untrusted inputs: user chat, resource names, tags, descriptions, error messages, deployment history, exported templates, approver-pasted text.

1. **Template policy gate (deterministic, before any preview):** allow-listed resource types and API versions; reject `templateLink` and unpinned or external modules, `deploymentScripts`, Bicep extensions, policy exemptions, role assignments outside an allow-list, outputs that call `list*()`, and secret literals. Previewing already sends the template to Azure, so gate first.
2. Prefer the model choosing **modules and parameters** over writing free-form Bicep.
3. Scripts are generated by code from the approved bundle, never written by the model. Validate and escape values to prevent Bash or PowerShell injection.
4. Render model and Azure text as plain text (no raw HTML, no auto-loaded links or images).
5. Agents have no tools for approving, executing, editing rules or sending messages. The "Make it a rule" noise action is a human-only action, restricted to approvers, because a bad rule hides future changes.
6. Prompt Shields helps but is only one layer: document attack detection is off by default in Foundry and the models are primarily trained and evaluated on English, so test with Spanish if the chat is used in Spanish. With Claude in Foundry there is no built-in content filtering, so the app must call content safety itself ([Claude models](https://learn.microsoft.com/azure/foundry/foundry-models/concepts/claude-models)).

### S5. Approval integrity

- Immutable approval bundle and hash (see section 4); store the bundle itself, not only the hash.
- Approvals reference version ID and hash, approver object ID, and time; checked again by the executor, which reads them with its own read-only database access and trusts nothing sent by the web app. Signing approvals helps only if the signer verifies the approver's own fresh token and the bundle hash itself; a signer that signs whatever the web app forwards adds nothing against a compromised web app.
- Approve only from the web app, with fresh authentication. Entra authentication context for step-up is worth evaluating (not validated here).
- Pin Bicep version and modules; executor deploys the stored JSON and never recompiles.
- Manual mode is **detective**, not preventive. Say so in the product.

### S6. Audit

- Append-only ledger tables, digests to immutable storage with a locked retention policy, periodic verification.
- Application identity without `db_owner`; writes through stored procedures; Entra-only authentication.
- Export Azure Activity log to Log Analytics and correlate by correlation ID.
- When one person is both approver and Azure administrator, full separation of duties is not possible. Have someone else own the audit storage and receive break-glass and rule-change alerts.

## Corrections to other documents (applied 2026-12-04)

Applied to 05, 06, 07 and the prototype after the third review; the table records what was wrong. The summary table and findings above describe the documents as they were before. Still open: the prototype scripts do not yet use stack what-if or compiled JSON.

| Document | Statement | Correction |
| --- | --- | --- |
| 05 | Delete and Replace come from what-if and "always show in red" | Replace is a flag the platform derives (immutable-property rules); Delete and Detach need stack what-if |
| 07 §4 | "Prod needs two approvals; backup approver": High | Fails as written: third prod approver, two approvals whoever requests |
| 07 §5 | "Verification (what-if must be empty)": High | "No unexplained differences", checked against live values |
| 07 §5, §6 | A soft-deleted Key Vault conflict is solved by purging | Recover or use a new name when purge protection is on |
| 07 §9 | "The platform never reads secret values" | Not true if app settings are managed or inferred: redacting collector (S3) |
| 05 | Hide `NoEffect` / `Ignore` | Hide `NoEffect` (property level) only; `Ignore` (resource level) can mean "not analyzed" |
| 05 | Filter plus agent is the noise solution | Consider stack noise reduction, without relying on it for post-deploy verification |
| 05, 07 | `ArmDeploymentResource` without a namespace | Use `Azure.ResourceManager.Resources.Deployments` |
| 06 | Script steps 2 and 4 use `az deployment group what-if` | Add stack what-if (Azure CLI 2.89.0+) |
| 06 | "One atomic Bicep deployment"; "Policy fails early and whole" | One approved unit, not atomic; do not assume preflight catches every denial |
| 06 | Verification "must come back empty" | "No unexplained differences" |
| 06 | `--template-file <x>.bicep` | Deploy the compiled, hashed JSON |
| 07 §0 | No .NET library to compile Bicep | `Azure.Bicep.RpcClient` (still runs the CLI) |
| 07 §4 | Office 365 connectors "are retiring" | Retired in May 2026 |
| 07 §7 | Drift detection: High | Partial (App Service configuration not covered) |
| Prototype | Replace/Delete rows, "match test exactly" | Label Replace as a platform rule; deletes of unmanaged items as out-of-band |
| Prototype | Approval rules (scenario D, requests by the DevOps approver) | Two approvals in prod; third approver |

## Spikes, in order

All need a throwaway subscription or resource group and explicit permission to create resources.

1. **Adoption (B3):** adopt one real hand-made app into a stack with no effective change. This decides whether the product works on the current estate.
2. **Preview identity:** deployment and stack what-if with `ProviderNoRbac`; record the minimum action list; check whether app settings appear in results.
3. **Noise:** plain vs. stack what-if on 2 or 3 real projects, before and after a baseline.
4. **Policy:** restrictions API and preflight against our actual `deny` and `modify` policies.
5. **App settings:** permission and output of the Key Vault reference status call; redacting collector.
6. **Manual mode:** template hash of a stack-created deployment vs. `calculateTemplateHash`.
7. **Executor role:** golden path end to end with the custom and constrained roles.
8. **Licensing and cost:** confirm Entra P2 / Governance; test budget and forecast calls on the current offer; compare one month of estimates with the invoice.
9. **Export:** measure how much cleanup exported templates need for the typical stacks.

## Recommendation

- **Phase 1 (see):** go. Inventory, comparison, read-only chat. Label inferred data.
- **Phase 2 (propose, manual run):** go after spikes 1 to 4 and after fixing B2, B8 and B9, and keeping post-deploy verification independent of the noise baseline. Start with the golden path for **new** projects, which avoids B3.
- **Phase 3 (the platform runs it when an approver presses Run):** only with separate executor host, constrained roles, the template policy gate and verified approval bundles.

## Revision history

- First version, 2026-12-04.
- Third review, 2026-12-04: confirmed the technical changes; completed the corrections table and fixed three minor points. Final at documentation and code level; tenant behavior is still unproven (see Spikes).
- Revised 2026-12-04 after two independent reviews: .NET SDK facts (Key Vault reference status, obsolete members), Azure CLI version for stack what-if, B7 and B9, noise-baseline masking, Key Vault recovery, history cleanup permission, content filtering for Claude, approval signing, several sources and the corrections table.
