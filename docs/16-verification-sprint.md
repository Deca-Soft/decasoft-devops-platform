# Verification sprint: what else the test environment can prove

> **Historical.** Written before the code it describes, and kept as a record. The current picture is in [00-overview.md](00-overview.md).

Date: 2026-12-05 · Planning by an Opus agent (nothing run against Azure). **One review only** (not yet reviewed).

Test environment (created 2026-12-04/05 with Sebs's OK): resource group `rg-appsettings-test-a1b2c3` (eastus2) in a test subscription, Linux S1 plan in **westus2** (S1 had no quota in eastus2, eastus, centralus), web app with a `staging` slot, Key Vault (access policies), storage account, custom role (site read + config list, assignable only to that group) and three temporary service principals with certificate sign-in (Reader, the custom role, Website Contributor) scoped to that group. Dummy canary values only. Scripts 01–05 in the session's temporary folder cover the [14](14-app-settings-analysis.md) test plan; a local hook stops the agent from reading settings, so Sebs runs the reading part.

State on 2026-12-05 after the app settings test: web app, staging slot and S1 plan **deleted** (no S1 cost); Key Vault, storage, custom role and the three test identities kept; Website Contributor **removed** from its test identity. Recreate with `07-recreate-app.sh` (add `--with-webcontrib` to give that role back) in the session's temporary `aztest` folder. Certificates (valid to 2026-12-19) in `%USERPROFILE%\.secrets\test`; budget USD 10 and tags `expires=2026-12-26` on the group.

## Verifications not covered yet

P0 = first week.

| # | Verification | Settles | Extra resources | Permissions | Effort | Priority |
| --- | --- | --- | --- | --- | --- | --- |
| V1 | Finish scripts 03–05, record results in 14 | 14 test plan; 11 #7 | none | OK | S | P0 |
| V2 | Inventory as Reader through Resource Graph with identities scoped per resource group; empty "project B" group with its own Reader; isolation, paging, throttling; secrets in `properties` or deployment history | 12 §6 options B and D; 08 §1, S1 | empty group + identity, USD 0 | role assignment | S | P0 |
| V3 | On-behalf-of reads: app registration + test user with Reader on group A only; 403 on B; real user in the Activity log; token not read-only | 12 §6 options A and C | USD 0 | **Entra**: app registration, test user, consent | M | P1 |
| V4 | Change detection: Activity log delay; Event Grid system topic on the group to a storage queue; do settings writes and `config/list` calls arrive (`ResourceWriteSuccess` / `ResourceActionSuccess`)? Basis for "alert on unexpected callers of `config/list`" | 14 #5 and controls; 08 §7 | queue; Event Grid first 100k operations free | **register Microsoft.EventGrid** (subscription-wide, harmless) | S–M | P0 |
| V5 | Preview identity: smallest custom role for what-if with `ProviderNoRbac`; stack what-if (CLI 2.85 here; needs 2.89+ or the .NET SDK); values in results? result lifetime (N11) | 08 B1, spike 2; 11 #10 | USD 0 | custom role | M | P0 |
| V6 | What-if behaviour: immutable property change (no Replace, B2), `templateLink` not expanded (B8), `Ignore`/`Unsupported`, noise before/after a stack baseline | 08 B2, B8, spike 3; 05 | existing storage; collation test needs SQL (V12) | OK | S | P1 |
| V7 | Deployment stacks: template hash vs `CalculateTemplateHash`; ownership after a failed deploy; `detachAll`; `denyWriteAndDelete` with one excluded principal; **do deny settings block portal settings edits and `config/list/action`?** (then the redacting component needs `excludedActions`) | 08 spike 6; 11 #1; 10 deny settings | USD 0 | OK | M | P0 |
| V8 | `CanNotDelete` lock on the group blocks deleting deployments and role assignments | 08 B6; N6 | USD 0 | OK | S | P2 |
| V9 | Azure Policy on the group: deny built-ins with `DoNotEnforce`, tag policy in audit, `modify`; `checkPolicyRestrictions` from .NET vs preflight | 08 spike 4, §3 | USD 0 | policy assignment; PolicyInsights provider | S | P1 |
| V10 | Executor: user-assigned managed identity with federated credential (GitHub OIDC and/or Azure DevOps, N1 order); custom executor role; RBAC Administrator with a condition; locks role; deploys stored compiled JSON after a SHA-256 check | 11 #5, #1; 08 B5, S2, spike 7 | identity free; test repo or org | Owner; admin of a test repo/org | M–L | P1 |
| V11 | Key Vault in RBAC mode; references via managed identity; permission for the reference status call; purge protection and recover (B7) | 14 #9; 08 B7 | second vault, cents (purge-protected name reserved 7–90 days) | OK | S | P1 (B7 P3) |
| V12 | Audit database: Azure SQL free offer with ledger tables; UPDATE/DELETE blocked; DROP; retention by table per period; digests to immutable storage; Entra-only sign-in; app user without `db_owner`; trigger stopping self-approval | 11 #2, #4; N3; 08 S6 | free offer (Basic ~USD 5/month) | owner as SQL Entra admin | M | P1 |
| V13 | Budget on the group (also a safety net); cost query and forecast with the Reader identity; test delay (up to 72 h) | 08 spike 8, §3 | USD 0 | Owner; does Reader see costs? | S (wait 1–3 days) | P2 |
| V14 | Ownership tags: orphaned and expiring resources; owner tag pointing to a disabled user | 08 §1 | USD 0 | Graph `User.Read.All` (admin consent) | S | P2 |
| V15 | Step-up. Without P1: `prompt=login`/`max_age`, check `auth_time` and `amr=mfa`. Conditional Access authentication context needs Entra ID P1 (trial) and security defaults off: **only in a separate test tenant** | 12 §8; 08 S5 | free tenant + trial | Global Admin there | M | P2 |
| V16 | Script generator (Bash and PowerShell, values only in parameter files, hash check) run with hostile values (`"`, `$()`, backticks, `;`) against the test group | 11 #9, N5; 12 §7 | USD 0 | OK | M | P0 (mostly local) |
| V17 | Template guard on compiled JSON: rejects `list*` in outputs, `outer` scope, `templateLink`, `deploymentScripts`, settings writes; unit tests + one tenant check | 11 #6; 14 template gate | USD 0 | none | S–M | P0 (local) |

PIM needs Entra ID P2: skip unless a trial tenant exists.

## Suggested order

1. **Week 1, read path:** V1, V2, V4, V5, built as one small .NET 10 probe project that becomes the platform's Azure layer (credential per job: certificates locally, `ManagedIdentityCredential` later; Resource Graph inventory; redacting settings reader; change feed; previews). Prints only statuses, PASS/FAIL and canary hits. Azure tests run only when an environment variable is set.
2. **Week 2, previews and safety:** V7, V6, V9, V16, V17. Template guard, approved-bundle hash and script generator need no Azure: first real code in Domain and Application, with unit tests.
3. **Week 3:** V12 (settle the audit schema first), V3 (only if option C), V10, V13, V8, V11.
4. **Later:** V15 in a separate tenant, V14, PIM.

## Keep or delete the environment

Recommendation: **keep it for the sprint (2–3 weeks), hardened, and run the S1 plan only on test days.**

- Cost: S1 about USD 0.10/hour (~USD 70/month if left on); a plan can't be paused; slots need Standard or higher. Delete web app and plan when idle and recreate them with the setup script; keep vault, storage, identities and custom role (cents). Add a USD 10 budget on the group and a teardown date.
- Security: the group shares the subscription with other workloads; service principals are scoped to the test group; the owner's session is subscription Owner, so every script pins `-g`. Tests needing subscription scope belong in a separate test subscription.
- Certificates: unencrypted PEM files in a temporary folder, about 1 year validity by default (not checked). Shorten to about 2 weeks, move to a folder only the owner can read (or PFX / user certificate store).
- The Website Contributor principal can deploy code: remove its role assignment between test sessions.
- Tags `owner` and `expires=<date>`; optional free Activity log alert on role assignment writes in the group.

Cleanup order (deleting the group is not enough): role assignments → custom role definition → the three app registrations and service principals (they live in Entra) → resource group → purge the vault if soft-deleted. The Event Grid registration can stay.

## Results, 2026-12-05 (sprint week 1, built as Infrastructure.Azure)

Run by Claude under a standing authorization (create what is needed, free first, delete what costs). Every check is a test in `tests/Decasoft.DevOpsPlatform.AzureTests` (LocalOnly, skipped in CI; needs `DEVOPSAPP_AZURE_TESTS=1` and the variables in `LiveAzure.cs`).

| # | Result | Evidence |
| --- | --- | --- |
| V2 inventory | **Pass.** Resource Graph through the .NET SDK, one page of up to 1000 rows per call, skip token loop, `order by id`. Works with the developer session and with a test identity holding only `*/read` on the group. A group with no access or no resources returns an empty page, not an error. | `InventoryLiveTests` |
| V4 change feed | **Pass.** Event Grid system topic on the group → Storage queue `resource-changes` → `ChangeFeedIngestion`. Messages arrive Base64-encoded in the Event Grid schema; write and **action** events both arrive (`ResourceActionSuccess` includes `list*` actions, so "alert on unexpected callers of `config/list`" is feasible). 18 real events drained, each recorded once, none poisoned. Delay: under a minute. **Finding:** most events were `Microsoft.Storage/storageAccounts/listAccountSas/action`, very likely Event Grid's own delivery fetching a SAS for the queue; filter them (advanced filter or by caller) or deliver with a managed identity. | `ChangeFeedLiveTests`, `ChangeRecordPersistenceTests` |
| V5 preview | **Pass. Smallest role: `*/read` + `Microsoft.Resources/deployments/whatIf/action`** with validation level `ProviderNoRbac` (no write permission). Result format `ResourceIdOnly` for now; checking what `FullResourcePayloads` exposes (values?) is still open. The first run right after the role assignment failed once (assignment not propagated yet); reruns pass. | `PreviewLiveTests` |

**V4 noise rule (DOP-17).** `ChangeFeedIngestion` discards one kind of event before saving: Event Grid's delivery fetching an account SAS to write each event to the queue, which describes the feed, not a change anybody made. Every part must hold, compared ignoring case (fields of the [Azure Resource Manager event schema](https://learn.microsoft.com/azure/event-grid/event-schema-resource-groups)):

- operation `Microsoft.Storage/storageAccounts/listAccountSas/action`, event type `ResourceActionSuccess` and status `Succeeded` (a failed or cancelled attempt is kept);
- the role-assignment principal, `data.authorization.evidence.principalId`, equals `Azure:ChangeFeedDeliveryPrincipalId`, and its `principalType` is `ServicePrincipal`. The evidence names the principal the role was assigned to, which is a group when access came through one, so it is not proof of who called;
- the token's object ID (`data.claims`, claim `http://schemas.microsoft.com/identity/claims/objectidentifier`), when the event carries it, equals the same ID. A claim that does not equal it, or cannot be read, keeps the event. No other claim is read;
- the resource is the storage account of `Azure:ChangeQueueUri`: the account name comes from the queue host (`{account}.queue...`) and the resource ID must end in `/providers/Microsoft.Storage/storageAccounts/{account}`. The queue URI does not carry the subscription or resource group, so those are not compared.

`Azure:ChangeFeedDeliveryPrincipalId` is a GUID checked at start-up, and it needs a queue URI on a storage account host. Take it from a real `listAccountSas` event on the queue (its evidence principal and `oid`) before setting it; never guess it from the Event Grid resource. A discarded message is removed from the queue (not poisoned), leaves no row, is counted as `Discarded` and is logged with its message ID and operation only. Every other event stays signal: the same operation by another caller, type, status or account, other `list*` actions such as `config/list`, writes and deletes. With the setting unset nothing is discarded.

Created in Azure / Entra for these tests (all free or cents, kept for the sprint, listed for cleanup):

| Item | Where | Cost |
| --- | --- | --- |
| Queues `resource-changes`, `resource-changes-poison` | storage `stasta1b2c3` | cents (queue transactions) |
| Event Grid system topic `egst-rg-changes` + subscription `to-queue` (write, delete, action events) | test group | free tier (first 100,000 operations a month) |
| Role "Storage Queue Data Contributor" for the owner's user | storage `stasta1b2c3` | free |
| Custom role "DevOpsApp Preview (test)" (`*/read` + what-if), assignable only to the test group | subscription | free |
| App registration + service principal `devopsapp-preview-test`, certificate sign-in, assigned the preview role on the test group | Entra | free |
| Test certificate `CN=devopsapp-preview-test` (private key not exportable, valid to 2026-12-19) | the developer's `CurrentUser\My` store | free |
| Tag `changefeedprobe` on the storage account (used to trigger events) | test group | free |

Cleanup additions (before the group is deleted): delete `devopsapp-preview-test` (app registration removes the service principal), its role assignment and the custom role "DevOpsApp Preview (test)"; the Storage Queue Data Contributor assignment; remove the certificate from `CurrentUser\My`. The Event Grid topic and queues go with the group.
