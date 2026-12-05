# App settings: can the redacting component be built and is it secure?

Date: 2026-12-04 · First analysis by a fresh Opus agent; **second review (adversarial) by another Opus agent the same day**, its findings applied below (marked "R2"). Third review (check of the fixes) done the same day: five small fixes, applied. The three reviews are complete; what is left can only be settled by the tenant test. No Azure resource was touched and no real setting was read.

## Decision being validated

The platform reads App Service / Function App settings through a small separate **redacting component** that holds the permission, hides secret values and passes on only names, "is a Key Vault reference", a way to detect changes and the values of an **allow list** of ordinary settings. Agents never see hidden values and cannot call it ([12](12-security-overview.md) §6, [10](10-platform-settings.md)).

## Verdict

- **Buildable:** yes, with conditions. Deploying when ARM replaces the whole list has a workable design that compiles locally but is **not proven in a tenant**.
- **Secure:** not as written. It can be with the controls below. The component is one of the most valuable targets: one permission covers every app setting, connection string and publishing credential in its scope.
- **The platform does not add new readers of secret values, but it does not remove the existing ones either** (R2): Owner, Contributor and Website Contributor on an app, break-glass accounts, the app's own code and anyone who can deploy code can read them today.
- **Not every prototype promise can be kept.**
- The adversarial review found the main facts correct and the security story incomplete: more read paths and value stores than listed, and a test plan that would not catch them. All of it is now in this document.

## Prototype features

| # | Feature or promise | Delivered? | Note |
| --- | --- | --- | --- |
| 1 | Inventory panel with non-secret settings | Yes | Other settings show name plus "hidden" or "Key Vault reference" |
| 2 | Inferred connections | Partly | From references, identity-based settings and allow-listed URLs; hosts inside hidden connection strings are lost unless the component extracts only the host |
| 3 | Compare environments (settings) | Partly | Hidden values: only "same or different", with one fingerprint key and the limits in "Threats" (guessing through a dev app) |
| 4 | Scenario B: align 2 non-secret settings | Yes, with the merge design | Prototype text ("template declares every setting") must change |
| 5 | Scenario D detection and who | Partly | **Resource Graph does not cover App Service configuration**; the prototype said it did. Who: the Activity log names the caller of the configuration write. What changed: diff of component snapshots (scheduled or Event Grid) (R2) |
| 6 | Scenario D adopt | Yes for allow-listed; partly for hidden | Hidden values can be kept, not adopted |
| 7 | Scenario D revert | Yes for allow-listed and references; **not through templates for hidden plain values** | App Service can roll the whole configuration back to a snapshot without anyone seeing values, but it is imperative and all-or-nothing: it needs an exception to doc 06 (R2) |
| 8 | Deploying settings | Yes, conditionally | See below |
| 9 | Golden path Key Vault references | Yes | |
| 10 | Clone plan, never copy connection strings | Yes | Functions: `AzureWebJobsStorage` and, on EP1/Consumption, `WEBSITE_CONTENTAZUREFILECONNECTIONSTRING` usually hold a storage key unless identity-based settings or references are used (R2) |
| 11 | Verification of settings | Partly | What-if can't evaluate `list()` or secure values; compare component snapshots |
| 12 | Redeploy last good with settings | Partly | Hidden values stay as they are |
| 13 | Agents talking about settings | Yes | Only redacted data. Allow-listed values are still text an outsider may control: treat them as untrusted data in agent context (R2) |
| 14 | Settings page default | Fixed | Prototype default now "Redacting reader", as in doc 10 |
| 15 | Slots and slot-sticky settings | Partly | `slotConfigNames` and each slot managed the same way |
| 16 | Connection strings | Same as app settings | Key Vault reference status call exists in the SDK too (`GetWebSiteConfigConnectionString`, R2) |
| 17 | "The platform never reads secret values" (07 §9, 12 §6) | Only narrower | True form (R2): inside the platform, only the redacting component and the deployer identity (through ARM at deploy time) can read values; agents, templates, scripts, history and chat do not. Outside the platform, anyone with Website Contributor or higher on the app, the app's own code, anyone who can deploy code or open Kudu (`sites/publish/Action`), and break-glass accounts still can |

## Deploying when the whole list is replaced

| Option | Works? | Note |
| --- | --- | --- |
| A. All secrets are Key Vault references; template declares the full list | Yes, target state | A person creates the secret in Key Vault |
| B. ARM-side merge: platform-owned module reads with `list()` into a `@secure()` object and writes `union(kept minus removed, managed)` | Yes on paper, **unproven in tenant** | Template, params and script contain only the expression. Deployer needs `config/list/action`. What-if can't show the merged result; approval must say unmanaged settings are kept as they are at deploy time |
| B in one file | No | Bicep `BCP121` |
| C. Settings not managed by template | Partly | B and D then need imperative commands that doc 06 forbids |
| D. One resource per setting | No | Read-only resource, not deployable |
| E. Platform reads values into the parameter file | Rejected | Values everywhere |
| F. App Configuration references | Later | Larger change |

**Recommended:** A for new apps and as the goal; B for adopted apps with a per-app migration to references. Same for `connectionstrings`, `slotConfigNames` and slots.

Extra conditions for B (R2):

- **Letter case.** `contains()` on an array is case-sensitive, so removing `foo` would not remove `Foo`. The platform normalizes names and rejects names that differ only by case before building the parameters.
- **Restart.** Every add, remove or edit of app settings restarts the app; whether a write with no real change also does is to be tested. Skip the deploy when the fingerprints show nothing to change; tell the approver a restart will happen.
- **Lost update.** A portal edit between `list()` and the write is overwritten. Detect it by comparing snapshots before and after.

**Template gate**, checked on the **compiled ARM JSON**, not on the Bicep source (R2): no `list*` call outside the pinned module (matched by digest), which also covers function keys (`sites/host` `listKeys`) and publishing credentials; every nested deployment uses `inner` scope; user templates may not deploy `sites/config/appsettings` or `connectionstrings`, nor `siteConfig.appSettings` on an existing site; no `list*` in outputs; `debugSetting` none; never `--debug`.

## Verified facts (official documentation)

- Reading all values needs `Microsoft.Web/sites/config/list/Action` (also publishing credentials). [Permissions](https://learn.microsoft.com/azure/role-based-access-control/permissions/web-and-mobile#microsoftweb)
- **There are also narrower read actions** that Reader holds through `*/read`, for example `sites/config/appsettings/read` ("Get Web App settings"), `sites/config/web/appsettings/read` ("Get Web App Single App setting"), `sites/config/web/connectionstrings/read` and `sites/config/snapshots/read`. **Whether they return values is not known**; the test must probe each one (R2). Same page.
- Configuration snapshots have their own secret action, `sites/config/snapshots/listsecrets/action` (R2). Same page.
- Reader cannot see values in the portal; Owner, Contributor and Website Contributor can. [Configure](https://learn.microsoft.com/azure/app-service/configure-common)
- Every add, remove or edit of app settings restarts the app (R2). Same page.
- Updates replace the entire `config/appsettings`. [IaC](https://learn.microsoft.com/azure/azure-functions/functions-infrastructure-as-code#application-configuration)
- `config/appsettings` single settings are read-only and cannot be deployed. [Template](https://learn.microsoft.com/azure/templates/microsoft.web/sites/config/appsettings)
- Secure parameters aren't saved to history; `--debug` and derived values can leak; a nested deployment with `outer` scope exposes secure values in deployment history. [Secure](https://learn.microsoft.com/azure/azure-resource-manager/bicep/data-types#secure-strings-and-objects)
- `contains()` on an array compares strings case-sensitively (R2). [Array functions](https://learn.microsoft.com/azure/azure-resource-manager/bicep/bicep-functions-array#contains)
- What-if doesn't evaluate `listKeys()` or secure values. [What-if](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deploy-what-if#unevaluated-expressions)
- Resource Graph change history excludes App Service configuration, keeps 14 days. [Changes](https://learn.microsoft.com/azure/governance/resource-graph/changes/resource-graph-changes)
- Custom backups store the app configuration in a ZIP in a storage account (R2). [Backup](https://learn.microsoft.com/azure/app-service/manage-backup)
- Configuration alone can be reverted to an earlier snapshot (`config/web/snapshots/{id}/recover`, "Reverts the configuration of an app to a previous snapshot"); `Restore-AzWebAppSnapshot` instead restores files too (R2). [REST](https://learn.microsoft.com/rest/api/appservice/web-apps/recover-site-configuration-snapshot)
- Basic publishing auth can be disabled by Policy. [Basic auth](https://learn.microsoft.com/azure/app-service/configure-basic-auth-disable)
- Key Vault reference status endpoint exists for app settings and connection strings; its required permission is not documented. [REST](https://learn.microsoft.com/rest/api/appservice/web-apps/get-app-settings-key-vault-references)

Proven locally (copies in [spikes/appsettings/](spikes/appsettings/)), and recompiled by the second review: the merge module and the full-list template compile with Bicep 0.47.16; in the compiled module the nested deployment has `inner` scope and the current settings are a `secureObject`; the single-file merge fails with `BCP121`; `Azure.ResourceManager.AppService` 1.5.0 exposes get/update app settings and connection strings, `GetSiteConfigAppsettings()`, slot config names and publishing credentials (reflection only).

## Threats and required controls

Compromise yields every plain secret in scope and, with basic auth on, code deployment.

Leak paths: misclassified allow-list values; logs and error messages (including provider errors with derived values from the merge); brute-forceable fingerprints; chat; what-if "before" values; deployment history; the Admin widening the allow list alone; slot swaps. Added by R2:

- **Configuration snapshots** (`snapshots/listsecrets`).
- **Custom backups**: a ZIP with the app configuration in a storage account.
- **Kudu with Entra sign-in** for anyone with `sites/publish/Action`; turning off basic auth does not close it.
- **Guessing through comparison**: someone who controls a dev app sets a guess there and asks "same or different" against production; a short secret can be confirmed that way, whatever the fingerprint key.
- **Allow-listed URLs** can carry credentials in the user part or in query strings (`sig=`, `code=`).
- **Prompt injection**: allow-listed values are text that reaches agents.

Controls: own host and identity, callable only by the backend, never an agent tool; custom role (`sites/read`, `sites/config/read`, `sites/config/list/action`, slot equivalents, **never `sites/publish/Action`**), one identity per environment; disable SCM/FTP basic auth; fail-closed allow list with value-shape checks and secret scanning; allow-listed URLs reduced to scheme + host + path; allow-listed values marked as untrusted data for agents; values only in memory; fingerprint key never leaves the component; comparisons only between environments of the same project and names the requester can see, never an ordinary value against a hidden one, rate-limited and logged; canary secrets scanned across logs, database, chat and what-if stores; scan previews and errors before storing; restricted backup storage; alert on `config/list/action` and `snapshots/listsecrets` callers other than the expected identities (the Activity log records them); audit and rate limit. Proposed: widening the allow list needs a second person or an alert (an exception to "the Admin acts alone" that Sebs has not decided).

## Unproven until tested in a tenant

What Reader can call and see, **including the narrower read actions above**; whether what-if "before" shows values; whether the merge deploys and keeps values out of history, stack records and errors; whether deploying a site without `siteConfig.appSettings` leaves settings intact; whether a merge with no changes restarts the app; whether the parent and the inner merge deployment names conflict; change detection signals and delay; slot swaps; what snapshots and backups expose.

## Test plan (needs Sebs's permission; not run)

Throwaway resource group, dummy canary values only, about half a day, **under about USD 5** if deleted the same day (S1 Linux is roughly USD 0.10 an hour; the rest costs cents). Needs one Linux **S1** plan for a few hours (for a slot), a web app plus a staging slot, a Key Vault, a storage account; identities: Reader, custom settings reader, what-if, deployer, Website Contributor. Creating the custom role definition needs Owner or User Access Administrator; assigning roles needs User Access Administrator or Role Based Access Control Administrator (R2).

Canaries are searched for as the literal value **and** as base64, URL-encoded, JSON-escaped and a 12-character substring (R2).

1. Settings: 2 ordinary, 1 Key Vault reference, 1 plain canary, 1 connection string with a second canary, one slot-sticky.
2. As Reader: GET `config/appsettings`, `config/web/appsettings/{name}`, `config/web/connectionstrings/{name}` (routes inferred from the action names; confirm in the REST reference), `config/web` (`siteConfig.appSettings`), `config/connectionstrings`, `config/configreferences/*` and `config/web/snapshots`; query the Resource Graph `resources` table; read deployment operations. Expected: no canary anywhere; the list call returns 403.
3. Custom role can list; with basic auth off, publishing credentials get 401. Website Contributor and Kudu (Entra sign-in) probes, to record who else can read.
4. What-if and stack what-if (`ProviderNoRbac`) with an identity **without** `list`: it succeeds and no canary appears.
5. Deploy the merge module: kept, added, removed (including `Foo` vs `foo`); canary absent from history, operations, stack, Activity log, errors. Record whether a no-change merge restarts the app; edit in the portal during a deploy.
6. Full-list deploy removes a portal-added setting; site deploy without `appSettings` leaves them.
7. Detection: portal change and slot swap; Activity log, Event Grid, Resource Graph, snapshots.
8. Provoke a merge error and look for the canary.
9. Take a custom backup and a configuration snapshot; check what they expose and to whom (R2).

## Tenant test results (2026-12-05)

Run by Sebs in the throwaway group `rg-appsettings-test-a1b2c3` (Linux S1, staging slot, Key Vault, storage) with dummy canary values; identities: Reader, the custom settings-reader role, Website Contributor, and Sebs (Owner). Outputs scanned for every canary in literal, base64, URL-encoded, JSON-escaped and 12-character forms; only file names and hits were printed.

| Question | Result |
| --- | --- |
| Can **Reader** see any value? | **No.** `list` on app settings, connection strings and slot settings: 403; publishing credentials: 403; Kudu: 403. `GET config/appsettings`, `GET config/connectionstrings`, `config/web`, Key Vault reference status, snapshots list, Resource Graph (`resources`, `appserviceresources`, `resourcechanges`) and deployment history answer, but **no canary in any of them** |
| Narrower single-setting routes (`config/web/appsettings/{name}`) | Rejected (method not allowed / not found) for every identity |
| Custom settings-reader role | Lists app settings, connection strings, slot settings **and publishing credentials** (as Learn says); Kudu 403 |
| **Website Contributor** | Lists everything, and **Kudu with Entra sign-in returns the settings with the Key Vault reference already resolved to the secret value**, also with basic auth off. Key Vault references do not protect against this role |
| Basic auth off | Kudu with publishing credentials: 401. The custom role can still list the credentials |
| Merge module (option B) | Works: changed, added and removed as asked; unmanaged plain secret kept. Canary absent from 30 files (deployment history, operations, exported templates, what-if, errors) |
| Provoked error in the merge | Deployment failed, settings intact, no canary in the error or history |
| Letter case | Removing `ordinary_a` did **not** remove `ORDINARY_A`; managing `new_one` **renamed** `NEW_ONE` to `new_one` (object keys case-insensitive in `union`). Name normalization is mandatory |
| Site deploy without `appSettings` | Settings untouched |
| Full-list deploy | Removes everything not declared, including a portal-added setting |
| Slot swap | Slot-sticky setting stayed with its slot; others swapped |
| What-if as Reader or custom role (`ProviderNoRbac`) | `AuthorizationFailed`: the preview identity needs its own what-if permission |
| Activity log | Records `config/write`, site writes and swaps with the caller. **Did not show the `config/list` calls** made by the custom role and Website Contributor (one slot list by the owner appeared). Possibly delay; "alert on unexpected `config/list` callers" can't rely on it until proven |
| Resource Graph change history | Recorded 8 changes on the site and slot that mention app settings, **without values**. Corrects "excludes App Service configuration" partly: which changes it shows needs a closer look |
| Snapshots | 14 listed on S1; the list has no values |
| Restart on a no-change merge | Probable (more container start lines) but the measure is not reliable |
| Custom backup | Succeeded; the test could not download the blob. Inconclusive |

Consequences for the design: Reader-based reads leak no values (good for options C/D); the redacting component's role also exposes publishing credentials, so basic auth must be off and the role treated as highly sensitive; **Website Contributor (and above) means "can read every secret of the app, Key Vault references included"**; the alert control needs another signal (diagnostic logs or Event Grid, test V4); the preview identity needs a role with the what-if action.

## Corrections applied after the second review (2026-12-04)

- Prototype: Scenario D no longer says drift is detected by Azure Resource Graph.
- Prototype `data.js`: settings default is "Redacting reader", as in doc 10.
- Prototype Scenario B and drift excerpts: describe the platform's merge module instead of "the template declares every setting".
- 07 §9 and 12 §6: narrower "who sees values" statement.
- The security page keeps "The platform filters out secrets before anything reaches the agent" (chosen by Sebs); the precise version is in 12.
