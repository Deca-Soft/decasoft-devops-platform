# Platform settings

Date: 2026-12-04 · Status: Sebs asked to turn the policy-like open decisions of [08-review.md](08-review.md) into settings. Defaults are proposals. The prototype shows them on `settings.html` for the Admin role (values are recorded only).

## Settings

| Setting | Values | Proposed default | From decision |
| --- | --- | --- | --- |
| Production approver pool | List of people; production needs two who are not the requester | At least 3 people (names to set) | 1 |
| Block approving your own version (triggered, edited or authored) | On / off | Off for DevOps approvers and Admin: they may approve their own edit, which is recorded and reported to the requester ([09](09-agent-review-rules.md) §7; Sebs, 2026-12-04) | 2 |
| Template guard allow-list | Resource types and API versions, role definitions, and the `list*` and `reference` functions a resource may call, per blueprint | Not an Admin setting (DOP-96, 2026-12-07): each blueprint's allow-list is code in its registry entry, reviewed in the same PR as its template (a changed template is a new blueprint version). The two only make sense as a pair, and as a setting one Admin could loosen the gate alone (see "Rules for settings") without the review the template gets. `deploymentScripts`, modules and policy exemptions are refused whatever the allow-list says | 3 |
| Stack deny settings, per environment | `none` / `denyDelete` / `denyWriteAndDelete` | `none` | 8 |
| Emergency (break-glass) elevation in the platform | On / off. Off does not remove the tenant's emergency accounts | On | Sebs, 2026-12-04 |
| Break-glass role and eligible people | Role, people, maximum duration | Contributor, never Owner | 9 |
| App settings read mode | Names only / redacting reader | Redacting reader with an allow list of values (Sebs, 2026-12-04; to be validated) | 10 |
| Audit retention | Period | To set | 11 |
| Cost increase that needs an extra approval | Amount or percentage | To set | 12 |
| Dev exemptions from private endpoints | Exemption list with expiry | None | 13 |
| Where access requests are approved | PIM / platform (PIM needs licensing) | PIM if licensed | 14 |
| New noise rule affecting production needs a second approver | On / off | On | [09](09-agent-review-rules.md) |

## Rules for settings

- Production settings are managed by the **Admin** role. At least one person holds it and there can be more; another role may be added later. Several people can approve production requests (Sebs, 2026-12-04).
- The Admin does not need a second person to change a setting, including loosening it. The change is recorded as self-approved by the Admin (Sebs, 2026-12-04). This covers settings only; a requester still cannot approve their own request.
- Every change is audited (who, when, before, after, reason).
- A change applies to new request versions, never to approvals already given.
- Not configurable: the requester cannot approve their own request, agents never get write access, and the platform runs nothing without a recorded approval.
- With only two approvers, "Block approving your own version" and the production rule can leave a request with nobody to approve it. The platform must warn when the pool is too small.
- The template guard and the audit ledger cannot be switched off; only their contents and retention are settings.

## Sign-in

The platform signs users in with Microsoft Entra ID and Microsoft Entra multifactor authentication, with step-up verification before each approval (DOP-43) and, once they exist, before each setting change and Run (details and the table by stage in [12](12-security-overview.md); not yet tried in the tenant).

## Closed decisions (2026-12-04)

| Decision | Question | Answer from Sebs |
| --- | --- | --- |
| 4 | Executor identity per environment or per subscription | Per environment, production separate |
| 5 | Platform-side list of immutable properties, and stack what-if as script step 2 | Adopt both |
| 6 | "Redeploy last good" before the first verified version | Hidden until a version has verified |
