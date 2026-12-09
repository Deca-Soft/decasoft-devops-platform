# Agent review rules

Date: 2026-12-04 · Status: requirements requested by Sebs, partly reflected in [12](12-security-overview.md). In the prototype: §6 (scenario E) and §7 (scenario F, with the limits of a prototype); the rest is not. Items marked **to confirm** are open.

## 1. Three reviews

Every analysis, review or decision made by an agent goes through three reviews.

| Review | Role |
| --- | --- |
| 1 | Check the output; fix what it finds |
| 2 | **Adversarial:** try to prove the output is wrong or unsafe. Every objection needs evidence (what-if line, policy result, template line, documentation) |
| 3 | Check the fixes from review 2 |

- Review 3 is skipped when review 2 finds nothing new (confirmed by Sebs, 2026-12-04); reviews 1 and 2 always run.
- **To confirm:** whether the rule covers only the platform agents or also the work done on this repository.
- If review 3 still finds a serious problem, nothing is sent forward and a person decides. For the submit check, that person is first the requester, who fixes the draft or confirms each must-answer finding with a reason (informational ones are acknowledged together) before submitting, then the approver, who sees the findings and the answers ([23](23-agent-chat-design.md) §4.4). The rule covers both reviewer jobs: the submit check before submission and the risk explanation for the approver. Each review is a separate call with no tools and a fresh context, given only the earlier reviews' structured findings; reviews 2 and 3 get only the user's words, the draft and the flags, never tool results or the assistant's text (the draft's values and target names may still come from Azure). A review that was skipped or failed is marked for the approver ([23](23-agent-chat-design.md) §4.4, decided by Sebs, 2026-12-06).
- Reviews do not replace deterministic checks or human approval.
- **The reviewers' prompt rules** (DOP-164) are in [`src/Decasoft.DevOpsPlatform.Infrastructure.Claude/Prompts/Reviewers/`](../src/Decasoft.DevOpsPlatform.Infrastructure.Claude/Prompts/Reviewers/): `review-rules.md`, shared by every reviewer, then one part per role (requester side 1–3, approver side 1–3). They hold the closed list of finding codes and the `submit_check` rules of [23](23-agent-chat-design.md) §4.4, and change only with a red-team run (§2). Each role's prompt with its output schema stays within 8,192 bytes.

## 2. Adversarial tests

Before changing a model, a prompt or a tool, run simulated attacks against the agents: instructions injected in resource names, tags, error messages, chat text and approver comments. A failed case blocks the change.

## 3. Extra review on demand

When the final result raises doubts, the DevOps approver can request one more review and add a comment for the agent.

- Recorded: who asked, what they wrote, what the agent answered.
- It cannot skip deterministic checks or approve anything.
- If the script changes, it is a new version: earlier approvals no longer apply and the three reviews run again.

## 4. Doubts in the side-by-side diff, and learning

When the agent is not sure about a change, the doubt is shown on that line of the side-by-side diff (current vs. proposed). The DevOps approver decides: **noise**, **real change** or **don't know**. The decision is stored and used next time (rules in Azure SQL; the model is not retrained).

Proposed limits:

- Narrow match: resource type, property, and before and after values; starts in one project and environment.
- Never learned as noise: deletes, detaches, replaces, resources that were not analyzed, and security properties (public access, network rules, TLS, authentication, identity, role assignments, locks).
- Learned items stay collapsed and expandable, show who decided and when, and can be revoked.
- Only people create rules.
- **To confirm:** whether a new rule that affects production needs a second approver.

## 5. Pre-deploy verifier (proposed, not confirmed)

A last check just before execution, against the live state:

1. Deterministic checks that block: bundle matches the approval, what-if still matches, preflight and Policy, quota and names, soft-deleted vaults, locks, executor permissions, deployment history limit, dependencies and backups for deletes.
2. An agent that reasons over those results and the related history. It can only warn or stop; it cannot approve or override a blocking check.

It reduces deployment errors but does not remove them; recovery options are still required.

## 6. The assistant checks that a request makes sense

The chat analyzes what the user asks and detects ambiguities and mistakes. Example: the user asks to delete a database of one project and then names a database that belongs to another project.

- Every name in a request is checked against the inventory by code: does it exist, which project and environment owns it, who uses it.
- On a mismatch, several matches or no match, the assistant says what it found and asks. It never guesses or silently picks one.
- No proposal is created while a mismatch is open.
- Deletes **and edits**: the assistant shows the exact resource, project, environment and what uses it, and the user confirms that resource. Dependents are inferred and may be incomplete (see [08-feasibility-validation.md](08-feasibility-validation.md) B4), so an empty list is not proof that nothing uses it.
- The same checks run again in the reviews and before deployment. Before the request is sent for approval, the submit check compares the draft with what the user wrote. Code flags targets and fields whose value the user did not write before the assistant or Azure did, values that literally match Azure text in tags or names, production (confirmed only with a **Yes, production** click), security-sensitive fields and unnamed deletes; the reviewers look for reworded or encoded values and changes larger than asked. The approver sees those findings and the user's answers, never the chat ([23](23-agent-chat-design.md) §4.4).

### Creating several resources, or a whole project with subprojects

Rare, but where mistakes are expensive. The assistant helps by building a plan before any template:

- A tree of project, subprojects, environments and resources that the user confirms, one subproject at a time.
- What is shared between subprojects (plan, database, Key Vault, network) and what is dedicated is asked explicitly, never assumed.
- Checks by code: names already taken or colliding between subprojects, references to another project's resources, missing dependencies, creation order, required tags and Policy, total cost against the budget.
- Anything unclear becomes a question; nothing is filled in by guessing.

Feasible with limits: these checks catch inconsistencies, not wrong intentions. It needs subprojects in the platform data model, which does not exist yet. Not in the prototype.

## 7. Manual edits, validation and the agent's role

Requested by Sebs, 2026-12-04. The agent helps; it does not do all the work. Whoever requests or approves keeps full control of what they send or accept.

- Anyone working on a request can edit it by hand: template, parameters **and script**.
- They can validate before sending, as often as they like: syntax and compile, platform rules, Azure validation and what-if. The platform validates again on submit.
- The reviewer agent helps with the edit: explains errors and proposes changes. The person accepts or rejects each one; the agent never changes the text on its own.

Proposed limits (not confirmed):

- Syntax errors block sending; agent warnings do not.
- Every edit is a new version, with who edited it, a diff, the reviews and a new approval.
- Hand-written commands are highlighted for the approver: they run outside the single deployment, so a rollback does not cover them, and syntax checks cannot tell what they will do. When the platform runs the change (Phase 3, after an approver presses Run) they would run with the executor's identity.
- A requester never approves their own request.
- Compiling hand-written templates is isolated and restricted to allowed module sources.

### The approver edits and approves

Decided by Sebs, 2026-12-04: the DevOps approver or Admin who finds a mistake (a name against the naming convention, something in the script) can fix it and approve that version, without sending it back to the requester. Conditions:

- The edit is recorded.
- The requester receives a report comparing **what they asked for** with **what was approved**.

Proposed details (not confirmed):

- The report shows who edited and approved, when, the reason, a side-by-side diff, and the differences in resources and cost; after execution it adds what was actually deployed.
- The report informs; it does not wait for the requester's answer.
- The edited version is validated and reviewed again before it can be approved.
- Production still needs its two approvals; the second approver sees the diff.

### Approving a request (built in DOP-100)

Decided by Sebs on DOP-100, and built in `ChangeRequestApprovals` (the transitions are in [18](18-architecture-gaps.md) #12):

- Approver, BackupApprover and Admin approve or reject (`ApproveRequest`). The requester never decides on their own request, even when they also hold Approver: refused with `change_requests.approver_is_requester`, and a check constraint refuses the row too.
- A decision carries the request version the approver read and the bundle hash they saw. A newer version or a different hash is refused as a conflict; the approver reads the request again.
- **Production takes two approvals.** When the environment is production, the latest version needs two approvals from two different approvers, neither of them the requester, both on that version's bundle hash. The first leaves the request submitted and waiting; the second approves it. A new version drops a waiting first approval: it was for another bundle. Each decision records whether the production rule applied. In the database an approver decides at most once per version.
- An environment can't start or stop being production while it has an open request (`projects.environment_has_open_change_requests`). The edit checks for open requests inside its own transaction, and a decision happens while its request is open, so a request is decided under the rule its environment had when it was made, and a request approved once outside production never ends up approved in production. The run step will check the approvals against the environment's production flag as it is then ([18](18-architecture-gaps.md) #12).
- Approving rebuilds the version's bundle from its latest preview with today's script generator; if the hash is no longer the one the approver saw, the approval is refused (`change_requests.scripts_changed`) and the request needs a new version. A bundle the scripts can't deploy (an unmanage mode that deletes what its blueprint doesn't name, a resource group the scripts can't name whole) is refused too, as it is for a version and a preview ([06](06-deployment-model.md)).
- Approvers decide on the requests their request scope sees, resolved from the roles Entra ID verified for the decision, not from the roles the sign-in token still carries.
- A request made on the form has no conversation, so no AI check ran on it; its origin is stored and read with the request, so the approver's page (DOP-101) shows "Created from the form: no AI check".
- The approver edit above is not built yet: only the requester adds versions to their request.

## Related

[05-what-if-noise.md](05-what-if-noise.md) · [08-review.md](08-review.md) · [08-feasibility-validation.md](08-feasibility-validation.md)
