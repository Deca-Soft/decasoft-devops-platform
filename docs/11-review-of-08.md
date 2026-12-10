# Check of the independent review (08)

> **Historical.** Written before the code it describes, and kept as a record. The current picture is in [00-overview.md](00-overview.md).

Date: 2026-12-04 · Checked by a fresh Opus agent (read-only on the repository and Azure); validity decided by the main session. Line numbers and "current" behaviour refer to the files **before** the fixes in the last section.

> Later the same day: the prototype gained manual edits, request checks, an Admin role and settings. Current project state: [13-project-status.md](13-project-status.md).

## Bottom line

- The counts in [08-review.md](08-review.md) are correct (47 findings: 1 Critical, 9 High, 26 Medium, 11 Low; 17 marked fixed, 30 open) and no Azure claim in it was found wrong. S7, S8 and C16 need refinement.
- 08 is now out of date: later documents and prototype changes resolve or partly resolve several open findings. Use this file for current status.

| 08 status | Result | Findings |
| --- | --- | --- |
| Fixed | Confirmed (14) | C1, C3–C9, S2, S3, S5 (text), S6, S7, S8 |
| Fixed | Only partly (3) | C2, S1, S4 |
| Open | Still valid (17) | C14, C16–C19, X1, X3–X10, X13, X19, X20 |
| Open | Partly resolved (9) | C10, C11, C13, C15, X11, X12, X15, X16, X17 |
| Open | Resolved (4) | C12, X2; X14 and X18 only as written requirements, not designed |

S3 and S4 were checked against reference documentation only, not executed.

## Problems 08 missed

| Id | Severity | Problem | Checked by main session | Status |
| --- | --- | --- | --- | --- |
| N1 | High | Golden path created the federated credential inside the deployment, before the Azure DevOps service connection that produces its issuer and subject ([Microsoft](https://learn.microsoft.com/azure/devops/pipelines/release/automate-service-connections)) | Yes | Fixed |
| N2 | Medium | Scenario B v1 removed the production resource group lock and never restored it (introduced by the C12 correction) | Yes | Fixed |
| N3 | Medium | Append-only ledger tables can't delete old rows and an existing table can't be converted later, so audit retention is a schema decision | No | Open |
| N4 | Low–Medium | "Copy script" emitted a bare `@file.json`, which PowerShell rejects (rest of S1) | Yes | Fixed |
| N5 | Medium | A free-text project name went unquoted into `--project` | Yes | Partly fixed: quoted in the golden path; names containing `"`, `$` or backticks are still not escaped or validated |
| N6 | Medium–High | `CanNotDelete` locks on production resource groups block automatic cleanup of deployment history (800 limit) and deleting role assignments | Covered in 08-feasibility B6 | Open |
| N7 | Low | "Make it a rule" claims a History record that is never written | No | Open |
| N8 | Low–Medium | The prototype still shows template-generated secrets | No | Open |
| N9 | Low | The required `expires` tag, denied at management group scope, would hit production resources with no expiry | No | Open |
| N10 | Medium | Whether the platform is the only writer of infrastructure (08 decision 7) is in neither the settings nor the closed decisions | Yes | Open, deliberately not recorded as decided |
| N11 | Low | Stack what-if retention is documented in two different ways by Microsoft | No | Open |
| N14 | Low | Prototype texts still say verification "should come back empty"; docs 06 and 07 say "no unexplained differences" | Yes | Open |
| N17 | — | Suggests "block approving your own version" should not be a switch | — | Not adopted: Sebs decided it is a setting |
| N18 | Medium | Setting default "App settings: names only" conflicts with S5 (the template declares the full list) and with Scenario D | No | Open |
| N19 | Low | Prototype README lists scenarios A–D and omits the `prodapprover` role in its roles list | No | Open |

Other partial fixes still open: C2 (the Scenario B plan lacks `kind: 'linux'` and `reserved: true`).

Suggested severity changes: X8 and X9 Medium → High, X20 Low → Medium, C14 Medium → Medium–High.

Seen in the browser by the reviewer: Approve enabled despite a Policy "Block" (X20); the person who triggers a new version can approve it (X3); a superseded rollback request stays approvable (C14); "Redeploy last good" offered with no verified version (C13, decision 6 not applied); "Mark as run" sets Verified without evidence (X4); one click creates a noise rule on a production request (X13).

## To settle before the first backend code

1. What is approved and hashed, and that the executor deploys only the stored compiled template (X4, C15).
2. Who triggered, edited, authored and approved each version, enforced in the database; production approver pool names (X2, X3).
3. One open change per stack, superseding siblings (C14).
4. Audit storage and retention that works without deleting rows (X12, N3).
5. Executor identities and roles, and the split between web host and executor (X5).
6. Template guard: where it runs and its rules (X1).
7. App settings and secrets read path (X9, S5, N18).
8. Whether anything besides the platform may deploy infrastructure, including the generated infra pipeline (X8).
9. Script generation with typed parameters and per-shell escaping, one generator for view and copy (X7, N5, S1).
10. Preview interfaces: stack what-if, the immutable-property list as data, and what "Verified" means (C10, C11, N14).

Of 08's 14 decisions: 4, 5 and 6 are closed (not yet applied in the prototype); 2, 8, 9 and 13 are settings whose default can wait; 1, 3, 7, 10, 11, 12 and 14 are still open.

## Fixes applied after this check (N1, N2, N4)

- **N1:** the golden path now runs deployment (identity) → service connection → `az identity federated-credential create` with the issuer and subject read from the connection → pipeline. Added as an allowed exception in [06](06-deployment-model.md).
- **N2:** Scenario B v1 has a new out-of-band step that restores `lock-rg-customers-prod` after the deployment.
- **N4:** "Copy script" quotes parameter files like the script viewer.

Verification: all 30 scripts the prototype generates parse in Bash (viewer and copy text) and in PowerShell (viewer and copy text); the reviewer's headless browser run reports no errors. No command was run against Azure or Azure DevOps. The fixes themselves have not been independently reviewed.

## Not verified

Tenant behaviour (what-if on a collation change, stack ownership after a failed deployment, `templateHash` on stacks, deny settings exclusions, PIM approval APIs, Conditional Access authentication context), execution of any command, the guided tour, and pricing beyond internal arithmetic.
