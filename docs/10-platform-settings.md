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
- A change applies to new request versions, never to approvals already given. A kill switch is the exception: turning off platform execution (DOP-170) applies at once, to approved requests too ("When a change applies" below).
- Not configurable: the requester cannot approve their own request, agents never get write access, and the platform runs nothing without a recorded approval.
- With only two approvers, "Block approving your own version" and the production rule can leave a request with nobody to approve it. The platform must warn when the pool is too small.
- The template guard and the audit ledger cannot be switched off; only their contents and retention are settings.

## The settings store (DOP-206)

Every platform setting is kept in one store. DOP-206 built it with no setting of its own; the platform execution switch (DOP-170), the deploy script setting (DOP-155) and the agent limits (DOP-188) each add one definition to it, and the settings page and change log (DOP-178) read it.

- **Storage.** One temporal table, `PlatformSettings`, with a row per setting and its value as JSON; every earlier value stays in `PlatformSettingsHistory`. A setting with no row reads as its default in code, at version 0. A stored value the code can't read is reported with `settings.value_unreadable`, never replaced by the default; a change still replaces it, and the ledger keeps the stored text as the value before.
- **Who.** Reading is `ReadPlatformSettings` and changing is `ChangePlatformSettings`, both Admin only; anyone else is refused with `auth.forbidden` before the store is touched. `PlatformSettings.ChangeAsync` demands `ChangePlatformSettings` through `IActionGuard.DemandAsync` (the Entra re-read, DOP-42) as its first statement, before it reads or writes anything. Since DOP-170 it demands it through the guard's step-up overload (`DemandAsync(action, StepUpSubject.Setting(name), ct)`, docs/17 "Step-up verification"): every change, on or off, needs a verification with a second factor for that setting in the last five minutes.
- **Each change** carries the version the Admin read (`ExpectedVersion`; any other version is refused with `settings.version_conflict` and changes nothing), a command key (a repeat of the same command finds its ledger row and does nothing again; another command reusing the key is refused with `settings.creation_key_in_use`), and a reason. The reason is required, at most 500 characters, and scanned for secrets, because the audit ledger keeps it for good; a reason that looks like a secret is refused without repeating it. The value must meet its setting's save-time rules, and the first rule it breaks is the error's code. The `settings.changed` ledger row holds the setting's name, the value before and after, and the reason, in the same transaction as the value. Once the setting has a row, the ledger row is saved before the value changes; a setting's first change inserts its row first, because the ledger row names the row's id. A change to the value already in place writes and audits nothing.
- **When a change applies.** Each setting's consumer picks one of two reads, and its own ticket says which. The current value (`SettingStore.ReadAsync`) applies a change to everything from then on; a kill switch reads it this way, at the moment it acts, so DOP-170's platform execution switch is read at run time and turning it off stops even a request approved while it was on. The value in force when an operation was created (`SettingStore.ReadInForceAtAsync` with that time) applies a change to new operations only, such as an agent turn's limits (docs/23 D4): each row carries `ChangedAtUtc` from the app's clock (`TimeProvider`), and the read takes, of the row and its history, the highest version changed at or before that moment, or the default if none was. The history table is read directly, not with `FOR SYSTEM_TIME`, which leaves out a history row whose period has no length ([temporal tables](https://learn.microsoft.com/sql/relational-databases/tables/temporal/overview#how-do-i-query-temporal-data)).
- **Platform execution (DOP-170).** `PlatformSettingDefinitions.PlatformExecution`, `platform.execution`, a `bool` off by default. The Admin turns it on or off on the Settings page (`/settings`), a single switch with a required reason; DOP-229's full Settings page takes it over later. Run reads it with `SettingStore.ReadAsync` at the moment it is pressed, so turning it off stops even approved requests; a run already started finishes. Turning it on grants no Azure role: the deployment identity and its role come from the setup (docs/24 §13).
- **Adding a setting.** A `SettingDefinition<T>` in Application: a name (lower-case letters, digits, dots and underscores, at most 64), a default, and optionally the save-time rules its value must meet, each with a stable code. An on/off setting such as DOP-170's platform execution, off by default, is `new SettingDefinition<bool>("<name>", defaultValue: false)`. The Admin reads and changes it through `PlatformSettings.GetAsync` and `ChangeAsync`; the code that acts on it reads it through `SettingStore`, after its own authorization, with the read its ticket chose (see "When a change applies"). No new table, repository, migration or audit action is needed.

## Sign-in

The platform signs users in with Microsoft Entra ID and Microsoft Entra multifactor authentication, with step-up verification before each approval (DOP-43), and later before turning platform execution on and before Run (DOP-170) and before other setting changes once their screen exists (details and the table by stage in [12](12-security-overview.md); not yet tried in the tenant).

## Closed decisions (2026-12-04)

| Decision | Question | Answer from Sebs |
| --- | --- | --- |
| 4 | Executor identity per environment or per subscription | Per environment, production separate |
| 5 | Platform-side list of immutable properties, and stack what-if as script step 2 | Adopt both |
| 6 | "Redeploy last good" before the first verified version | Hidden until a version has verified |
