# What-if noise handling

Date: 2026-12-03 · Status: agreed with Sebs · revised 2026-12-04 after [08-feasibility-validation.md](08-feasibility-validation.md)

## Problem

Bicep/ARM what-if compares the template with the live resource. Azure stores more than the template says (default values, normalized formats such as `eastus2` vs `East US 2`, computed or read-only properties), so what-if can report **Modify** for changes that will not happen. In an estate built by hand, the first what-if runs against existing resources will be noisy. Too much noise makes approvers stop reading, or reject safe changes.

## Approach: two layers

1. **Deterministic filter (first).** Fast, free, always the same result.
   - Hide properties that what-if itself classifies as `NoEffect` (property level). `Ignore` is a resource-level type that can also mean "not analyzed" (expansion limits), so it is never hidden.
   - Deployment stack what-if also removes noise against the baseline of the last stack deployment. Useful before a change, but not proof after one (see below).
   - Apply a rules list of known noisy properties per resource type (e.g. `siteConfig.minTlsVersion` default, `location` spelling, `properties.provisioningState`).
   - Rules live in Azure SQL with who added them, when and why.
2. **Reviewer agent (second), only for what is left.** It classifies each doubtful change as **real**, **likely noise** or **unsure**, with a one-line reason the approver can read.

## Safety rules

- Nothing is hidden for good: filtered items are collapsed under "Probably no real change" and can always be expanded.
- **Delete**, **Detach** and **Replace** are never treated as noise; they always show in red. ARM what-if has no *Replace* type: the platform flags it from a list of properties that cannot change in place. Detaches and stack deletes only appear in the stack what-if.
- Verification after a deployment compares live values with the approved template. The stack noise baseline is taken right after deploying, so on its own it can hide a value that was not applied.
- The agent only labels and explains; it never removes a change and never approves.
- The approver has the last word on every item.

## Learning loop

When the approver confirms an item as noise ("Make it a rule"), it becomes a new deterministic rule. Over time the filter catches more and the agent is needed less. Every rule is auditable and can be removed.

## Implementation notes (.NET / Azure)

- What-if: `ArmDeploymentResource.WhatIfAsync` from `Azure.ResourceManager.Resources.Deployments` (the members in `Azure.ResourceManager.Resources` are obsolete) (or the `WhatIf` operation at resource-group scope) returns `WhatIfChange` items with `PropertyChanges` and their `PropertyChangeType` (`Create`, `Delete`, `Modify`, `Array`, `NoEffect`).
- The filter runs over `PropertyChanges` before anything reaches the UI or the agent.
- The agent receives only the remaining property changes plus the template snippet and the live value, never secrets.

## Prototype

Approval inbox → **What-if noise** card: raw count vs real count, collapsed list of filtered items with their source (filter rule or reviewer), verdict and reason, and the actions **Make it a rule** / **Treat as real**.

## Preview cleanup by the assistant agent (before submit)

The assistant agent reduces noise before the request reaches the approver:

1. Runs what-if on the proposed template.
2. For each false Modify caused by an Azure default, declares the value explicitly in the Bicep with the live value (e.g. `httpsOnly: true`, `minimumTlsVersion: 'TLS1_2'`).
3. Re-runs what-if until only real changes remain; whatever it cannot resolve is labeled **unsure** with a reason.

The approver sees this process in the **Preview cleanup** card (what-if run #1 → values made explicit → run #2 → filter and reviewer → real changes). Delete, Detach and Replace are never removed.

Permissions: the agent uses a custom role that allows only `Microsoft.Resources/deployments/validate/action` and `Microsoft.Resources/deployments/whatIf/action` (plus Reader). It cannot deploy or change anything. With the default validation level what-if checks that the caller could deploy every resource in the template, so a what-if-only identity must call it with `--validation-level ProviderNoRbac` (REST `validationLevel`, Azure CLI 2.76+), which checks only read permissions. See `08-review.md`.
