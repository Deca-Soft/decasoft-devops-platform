# Deployment model: one approved script, one deployment

Date: 2026-12-04 · Status: applied to the prototype · revised after [08-feasibility-validation.md](08-feasibility-validation.md); the prototype scripts do not yet include stack what-if or compiled JSON

## The rule

Every approved script is **one Bicep deployment, approved as one unit**. It is not atomic: a failure can leave part of it applied. Whatever the request changes (SKUs, instance counts, storage settings, managed identities, role assignments, Key Vault creation, app settings, locks) is a parameter or a resource in the Bicep template. The script never mixes a deployment with loose imperative `az` commands such as `az appservice plan update`, `az sql db update`, `az storage account update`, `az identity create`, `az keyvault create`, `az role assignment create` or `az lock create`.

Why:

- **One unit to approve.** The what-if of one template shows the whole change. Loose commands are invisible to the what-if and to the reviewer.
- **One unit to roll back.** Redeploying the previous template version undoes the whole change. Loose commands have no previous version.
- **No drift by design.** If a setting is only changed by a command, the next deployment of the template silently puts it back.
- **Policy usually fails early.** Preflight and Azure Policy stop many denied settings before anything changes (for example `storagePublicAccess = true` in "Make test match dev"), but preflight is best effort and does not guarantee it.

## Script shape

| # | Command | Purpose |
| --- | --- | --- |
| 0 | SHA-256 of `template.json` and `params.json` against the approved hashes | A changed or missing file stops the script before step 1: it names the file and exits with a non-zero code, having changed nothing |
| 1 | `az deployment group what-if --subscription <sub> --resource-group <rg> --template-file template.json --parameters @params.json --validation-level ProviderNoRbac` | Property-level preview; changes nothing |
| 1b | `az stack-whatif group create --subscription <sub> --resource-group <rg> --name whatif-<bundle hash> --stack-id /subscriptions/<sub>/resourceGroups/<rg>/providers/Microsoft.Resources/deploymentStacks/<stack> --template-file template.json --parameters @params.json --action-on-unmanage deleteResources --deny-settings-mode none --retention-interval P1D --validation-level ProviderNoRbac` | Replaces step 1 (and step 3) only when the stack deletes what it no longer has (`deleteResources`, below): the stack what-if reports each of those resources as Delete ([Learn](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks-what-if)). It stores a result resource in the group, kept for one day, the shortest retention the CLI takes ([Learn](https://learn.microsoft.com/cli/azure/stack-whatif/group)). A stack that only detaches keeps step 1 |
| – | The operator types `deploy` | The script asks after the preview. Only the exact word on its line goes on: any other answer (with a space or tab around it, a trailing carriage return, or an invisible character such as U+FEFF, U+00AD or a NUL byte), or none, ends it with exit code 0, having changed nothing. bash compares bytes; PowerShell compares UTF-16 code units ordinally. Both scripts read differently at a terminal and from redirected input. bash uses `IFS= read -r` at a terminal, which keeps line editing (a NUL typed there with Ctrl+@ is dropped, and the word is still the one the operator meant); redirected input is read one character at a time with `IFS= read -r -n 1 -d ""`, because a plain `read` drops NUL bytes without a sign. PowerShell uses `Read-Host` at a console, and the raw line when input is redirected, because `Read-Host` drops a trailing carriage return; it compares with `[string]::Equals(..., [System.StringComparison]::Ordinal)`, because `-cne` uses the invariant culture, which ignores those characters. Tests reach only the redirected branches |
| 2 | `az stack group create --subscription <sub> --resource-group <rg> --name stack-<project>.e<environment ID>.<blueprint>.<instance> --template-file template.json --parameters @params.json --action-on-unmanage detachAll --deny-settings-mode none` | The one deployment. No `--yes`, so az asks again before it changes an existing stack |
| 3 | `az deployment group what-if …` (same as step 1) | Verification: no unexplained differences against live values |

`template.json` is the compiled ARM template of the approved version, so the operator's own Bicep version cannot change what is deployed. Code generates the bash and PowerShell scripts from one step list (`DeploymentScriptGenerator`). Every value in a script is a GUID (the excluded principals: GUIDs separated by spaces), a validated name, a hash or the stack's ID built from them, single-quoted for its shell; parameter values appear only in `params.json`. The script's fixed texts (the prompt and its messages) are double-quoted and hold no character either shell expands.

Every `az` call names its subscription with `--subscription`. `az account set` would change the default subscription that every shell of the operator shares, so two scripts run at once could deploy into the wrong one.

`deploy.ps1` starts with `#Requires -Version 7.0`, so Windows PowerShell 5.1 refuses to run it, and is written with a UTF-8 byte order mark. Without the mark, 5.1 reads the file as Windows-1252, where some UTF-8 bytes of a non-ASCII name are single quotes or a non-breaking space, so the name would reach `az` broken (DOP-97 review: `rgĒxĒ` arrived as `rgÄ xÄ`). Tests run the script in 5.1 both ways.

A resource group whose name starts with a hyphen or holds a parenthesis can't be deployed by script (`deployments.resource_group_not_script_safe`), so a request version, a preview and an approval for one are refused too (DOP-100). Azure allows both, but `az` reads a leading hyphen as an option, and on Windows `az` is `az.cmd`, which expands its arguments inside a parenthesised block, so cmd.exe ends the block at the name's `)` and the command fails. A test runs the PowerShell script against a fake `az.cmd` of the same shape. Non-ASCII letters are allowed.

`--deny-settings-excluded-principals` takes one value, which `az` splits on spaces ([Learn](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks#protect-managed-resources)); the script passes the principals as one single-quoted value, separated by single spaces.

### Approval bundle

What an approver approves, and what the approval is bound to (`ApprovalBundle`): the schema version, the blueprint key and version, the compiled template, the resolved parameters, the SHA-256 of `template.json` and of `params.json`, the scope (subscription and resource group), the environment ID, the stack name, `actionOnUnmanage`, the deny settings, the Bicep version and the generator version. Approvals are stored since DOP-100, so every change to what the scripts do raises the generator version; `ScriptVersionPinTests` records the SHA-256 of both scripts for a fixed input under each generator version and fails when the scripts change under the same one. Approving rebuilds the bundle from the version's latest preview with today's generator and refuses the approval (`change_requests.scripts_changed`) when the hash is no longer the one the approver saw, so a stored approval never covers scripts it did not see. Its hash is the SHA-256 of the RFC 8785 canonical JSON of those fields, so key order does not matter and any changed field needs a new approval. The two file hashes bind the exact bytes the script checks, which canonical JSON alone would not (it reads numbers as doubles).

The scope comes with the deployment's inputs (`DeploymentInputs`), so the preview and the bundle read it from the same `PreparedDeployment` and can't name two different resource groups. `PreparedDeployment.Prepare` runs the template gate and the secret scanner over `params.json`, so a preview never sends parameters a bundle would refuse; the generator scans them again before it builds a bundle.

### Convention: deployment stacks

We use **one deployment stack per blueprint instance, at resource group scope** (`stack-<project>.e<environment ID>.<blueprint>.<instance>`, where `<blueprint>` is the blueprint's key and `<instance>` the instance's name), not `az deployment group create --rollback-on-error`. One stack per environment would hold every resource of the environment, so a request that deploys only one resource would leave the others out of the stack's template, and the stack would detach them (Sebs, DOP-97). The blueprint key keeps apart two blueprints whose instances share a name in one environment; the blueprint's version is not in the name, so a new version redeploys the same stack.

- A stack remembers which resources it manages and which template version was deployed last, so "redeploy the last good version" is always possible and always targets the same object.
- `--rollback-on-error` needs an earlier successful deployment in the same resource group. In an estate built by hand, the first deployment of an environment has nothing to roll back to.
- `--action-on-unmanage detachAll` is the default: a resource that is not in the template is **left alone, never deleted**. That matters while environments still contain hand-made resources. A blueprint deploys with `deleteResources` only when it names the resource types its stack may delete (`Blueprint.DeletedWhenRemoved`): today only `sql-database-private`, for its firewall rules, so an address a new version drops loses its rule ([Learn](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks#control-detachment-and-deletion)). `deleteResources` deletes only resources the stack already manages. Every other mode that deletes, and `deleteResources` for any other blueprint, is refused (`deployments.unmanage_mode_not_previewable`) by the generator, a request version, a preview and an approval through the same check (`DeploymentScriptGenerator.DemandDeployable`, DOP-100). `az deployment group what-if` ignores `--action-on-unmanage` ([08-review](08-review.md) C11), so the platform's preview also reads the stack (`PreviewExecution`, with the preview identity's `*/read`) and lists each resource the stack holds that the new template no longer deploys as a Delete; a Delete of a type the blueprint doesn't name fails the preview (`previews.deletes_what_the_blueprint_keeps`), so the request can't be submitted. A new version keeps the fields that name such resources (`Blueprint.KeptFields`: the database name, App Service's plan name), as it keeps the instance (`change_requests.kept_value_changed`).
- `--deny-settings-mode none` for now. Deny settings (blocking portal changes) come later, once drift handling is trusted. At most five principals can be excluded from them, and Azure returns no error for more, so the platform's own check is the only guard ([Learn](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks#protect-managed-resources)).
- The golden path deploys at **resource group scope** (`az deployment group what-if` / `az stack group create`), the scope the preview port uses: the resource group comes from the project's environment and is not part of the template.
- The environment segment is `e` followed by the environment's `int` key, not its name. Environment names are free text for people and reach only `params.json`; two environments whose names would slug alike still get their own stacks.
- Azure allows a stack name of 1 to 90 characters matching `^[-\w\._\(\)]+$` ([Learn](https://learn.microsoft.com/azure/templates/microsoft.resources/deploymentstacks#property-values)). The platform keeps a stricter rule: the project key, the blueprint key and the instance name are letters, digits and inner hyphens, so the name goes into a script as it is. A longer name is refused (`deployments.stack_name_invalid`). With `storage-private`, a 32-character project key and a 24-character account name, the name is 90 characters with a 9-digit environment ID and 91 with a 10-digit one (from 1,000,000,000), which is refused.
- The segments are separated by `.`, which Azure allows and no segment can hold, so two different inputs never give one name (DOP-98). With `-` as the separator, project `a` with blueprint `storage-private` and instance `x-e2-storage-private-y` in environment 1, and project `a-e1-storage-private-x` with instance `y` in environment 2, were both `stack-a-e1-storage-private-x-e2-storage-private-y`. The separator replaced a hyphen one for one, so the length limit above is unchanged.
- A change request names its stack from its own project key, environment, blueprint key and instance, never from free text, and at most one open request (Draft, Submitted or Approved) holds a stack in an environment. A request marked as run frees its stack, so a rollback below is a new request for the same stack.

## Rollback options

1. **Redeploy the last good version** (standard). Deploy the last verified template version to the same stack. It is a new request with its own approval; the request that ran is marked as run, which frees the stack for it. Use `deleteResources` only when the failed or unwanted change created resources that must go, and only for a blueprint whose stack may delete them (above).
2. **Fix forward with a new version.** A new version on the same request ("Fix as new version"), which needs its own preview and approval. The assistant will draft v(n+1) from the error; scenario C does this.
3. **Retry.** The same version again as a new attempt, with no new approval: the request is approved again on that version, then run and marked as run again, which checks it again. Refused when another request holds the stack or ran on it since, or when the approvals, the scripts or the environment's place no longer match what was approved ([18](18-architecture-gaps.md) #12).

Azure does **not** undo a failed deployment by itself: resources that finished before the error stay. The platform records this partial state (applied / not applied) and the verification what-if shows what is missing.

## Data is never rolled back

Rollback covers infrastructure and configuration only. Data is protected by other means:

- **Backups**: Azure SQL point-in-time restore, storage soft delete and versioning.
- **Soft delete and purge protection** on Key Vaults (purge protection is mandatory in prod).
- **Locks** (`CanNotDelete`) on production resource groups and data resources, declared in the template so every deployment keeps them.

A change that would lose data (for example a database **Replace**) must not be "fixed" by a rollback; it is rejected, and data changes go through a migration owned by the team.

## Allowed exceptions (out-of-band steps)

A step outside the deployment is allowed **only when Azure requires it**. It is a separate step with tone *warn* or *danger*, marked **Out-of-band**, and its explanation says why it can't be part of the deployment. Out-of-band steps are not covered by a rollback.

| Exception | Why it can't be in the deployment | Example |
| --- | --- | --- |
| Purge (or recover) a soft-deleted Key Vault before re-creating it | The deleted vault is no longer a resource in the group; a deployment can't purge it and can't create a vault while the name is reserved | PR-1046 v3 |
| Remove a lock that protects the resource being deleted or replaced | A `CanNotDelete` lock blocks the delete inside the deployment (it does not block updates; a `ReadOnly` lock does). Locks inherited from the resource group count too. The template re-creates the resource lock; a removed resource group lock is restored by its own step right after the deployment, even if it failed | Scenario B v1 (rejected) |
| Delete something no template or stack manages | A deployment can only delete what it manages; deleting a resource group is not a deployment | PR-1035, expiring environments, orphaned resources |
| Azure DevOps service connection and pipelines | They are Azure DevOps objects, not Azure resources; they point at the pipeline identity the deployment creates | Golden path |
| Federated credential of the pipeline identity | Its issuer and subject are produced when the Azure DevOps service connection is created, so it comes after it ([Microsoft](https://learn.microsoft.com/azure/devops/pipelines/release/automate-service-connections)) | Golden path |

Creating role assignments, managed identities, Key Vaults, locks, budgets and changing SKUs or storage settings are **never** exceptions (restoring a lock that an exception removed is part of that exception).

## In the prototype

- Script steps show an *Out-of-band* badge and a line under the script: "One deployment … N out-of-band steps".
- The script viewer marks those lines `[OUT-OF-BAND]`.
- Scenario C: the single deployment fails with `VaultAlreadyExists`; v3 adds the purge as an out-of-band pre-step, then the same deployment.
