# Platform deploy checklist

Date: 2026-12-05 · Status: to run before the first deploy of the Web host to App Service, and again whenever its app settings change. Started by DOP-47.

Most checks need only a setting's **name**: in the portal (App Service, Environment variables, the Name column). Only the non-secret settings this table names may be read by value: `AzureAd__Instance`, `AzureAd__TenantId`, `AzureAd__ClientId`, `ASPNETCORE_ENVIRONMENT` and `DOTNET_ENVIRONMENT`. Never print or copy any other value; app settings can hold secrets (CLAUDE.md "Azure and secrets").

## Resources from blueprints (DOP-203 to DOP-205)

The App Service plan and web app come from the `appservice-private.v1` blueprint, through a request, its preview, approval and a platform run (DOP-149, DOP-170), not by hand. The blueprint sets every app setting this checklist names for sign-in, the Entra ID check, the Azure and preview identities, the database connection (managed identity, no password), the circuit hub origin and forwarded headers (`ASPNETCORE_FORWARDEDHEADERS_ENABLED`); none is a secret and none is a Key Vault reference. **Every app setting of the web app comes from the blueprint, and none may be set by hand** (portal, `az webapp config appsettings set` or any other tool): the template holds the site's whole `appSettings` list, so each run replaces the list and drops a setting added by hand. A setting the Web host needs later, such as the `InternalAgent:*` settings of the agent chat (docs/24 §10), arrives as a new version of the blueprint. It attaches the Web host's and the preview's user-assigned identities by resource ID, and the run's identity needs `Microsoft.ManagedIdentity/userAssignedIdentities/assign/action` on both. **Pending (DOP-216):** `tools/setup` doesn't create those identities or grant that action yet, nor Directory Readers to the SQL server's identity (below). The platform's database comes from `sql-database-private.v1`: a new logical server for the platform (not `example-dev-sql01`), Entra ID only with an Entra group as administrator, and the database on the free offer with `AutoPause` at the monthly limit. Its allowed addresses are the web app's `possibleOutboundIpAddresses`, one firewall rule each; never the 0.0.0.0 rule. The server's system-assigned identity needs Directory Readers (or the Graph read permissions) before `CREATE USER ... FROM EXTERNAL PROVIDER` in "Database user" below; the bootstrap doesn't grant it yet (DOP-216). The migrations and `CREATE USER` (DOP-217) run from the operator's machine, so its address must be in the SQL list for that step: a new version of the database's request (a new request on the same server once the last one has run) adds it to `allowedAddresses`, and the next one removes it. The stack deletes the firewall rules a version drops (`deleteResources`, docs/06), so removing the address deletes its rule; nothing is left open by hand. A vault from `keyvault-private.v1` is for the Agents host; the Web host reads no secret and needs none. The rows below still apply: they check what the blueprints set.

## Sign-in (Entra ID)

The Web host refuses to start with a sign-in setting that points anywhere but Microsoft Entra ID (outside `Development`) or widens the token checks (in every environment): `EntraSignInOptionsValidator`, `OpenIdConnectOptionsValidator`. These checks make sure App Service does not depend on that refusal alone, and does not carry a setting that would make the first start fail. The committed `appsettings.json` has no `AzureAd` section, so App Service has to supply it.

| Check | Why |
| --- | --- |
| `AzureAd__Instance` is present and exactly `https://login.microsoftonline.com/` | The host refuses to start without it, and refuses any other instance (another cloud, a proxy, a local provider) |
| `AzureAd__TenantId` is present and is the tenant GUID, never `common`, `organizations` or `consumers` | Those would admit accounts from other tenants; the host refuses them |
| `AzureAd__ClientId` is present and is the app registration's GUID | The host refuses to start without it; it is also the only accepted token audience |
| `AzureAd__ClientCredentials__0__SourceType` is `SignedAssertionFromManagedIdentity` and `AzureAd__ClientCredentials__0__ManagedIdentityClientId` is the client ID of the Web host's user-assigned managed identity (`Azure__ClientId`); no other `AzureAd__ClientCredentials__*` entry, no certificate and no client secret | The host refuses to start without at least one `AzureAd:ClientCredentials` entry with a `SourceType` (`EntraSignInOptionsValidator`). With this one, Microsoft.Identity.Web redeems the sign-in code with a token of the managed identity, so App Service holds no credential of its own ([configure an application to trust a managed identity](https://learn.microsoft.com/entra/workload-id/workload-identity-federation-config-app-trust-managed-identity)) |
| The App Service's own app registration (`docs/24-setup.md`, step 2) has a federated identity credential for that managed identity: issuer `https://login.microsoftonline.com/<tenant-id>/v2.0`, subject the identity's object (principal) ID, audience `api://AzureADTokenExchange`. It holds no developer certificate | Without the credential every sign-in fails when the code is redeemed. A developer certificate on it would let a developer machine redeem codes as the hosted app |
| No `AzureAd__Authority` app setting, on the app or on any slot | `Authority` exists only for the local provider in `tools/LocalOidc`; outside `Development` the host refuses it |
| No `AzureAd__SignUpSignInPolicyId`, `AzureAd__ResetPasswordPolicyId`, `AzureAd__EditProfilePolicyId` or `AzureAd__Domain` | The policies are Azure AD B2C: a sign-up policy makes Microsoft.Identity.Web build the authority from `Domain` instead of `TenantId`; the host refuses the policies |
| No `AzureAd__MetadataAddress` and no `AzureAd__TokenValidationParameters__*` app setting | They reach the OpenID Connect handler directly: the discovery document, the clock skew, the accepted audiences and issuers |
| `ASPNETCORE_ENVIRONMENT` and `DOTNET_ENVIRONMENT` absent or `Production`; never `Development` or `Testing` | `Development` accepts a local `Authority` on `https://localhost`; `Testing` is the environment of the test sign-in handler |

## Entra ID check before write actions (DOP-42)

Before every write action the Web host asks Microsoft Graph whether the person's account still exists, is enabled and holds a role the action needs (`docs/17-code-architecture.md`, "Entra ID check before every write"). `EntraCheck__ServicePrincipalId` may also be read by value: it is an object ID, not a secret.

| Check | Why |
| --- | --- |
| `EntraCheck__ServicePrincipalId` is present and is the **object ID of the enterprise application** (service principal) of the app registration named by `AzureAd__ClientId`, not the client ID itself, taken **from the sign-in tenant** (`AzureAd__TenantId`): Entra admin center, signed in to that tenant, Enterprise applications, the app, Object ID; or `az ad sp show --id <AzureAd__ClientId> --query id -o tsv` after `az login --tenant <AzureAd__TenantId>` | Unset, the host refuses to start outside `Development`. Set to another app's service principal, every write is refused and an Error is logged. If the app is multi-tenant it has a service principal in other tenants too: one from another tenant, with the host's identity there as well, passes the host's app check, and every person is signed out at their first write |
| The Web host's identity (the user-assigned managed identity named by `Azure__ClientId`) holds the Microsoft Graph **application** permissions `User.Read.All` and `Application.Read.All`, granted with admin consent (for a managed identity: an app role assignment on the Microsoft Graph service principal, which is itself the consent). `User.Read.All` also covers the people search of Add member on Projects (`GET /users?$search`, DOP-78): it is the least privileged application permission for listing users ([user-list](https://learn.microsoft.com/graph/api/user-list)); no other permission is needed | Without them Graph answers 403 and every write is refused (`auth.account_unverified`); nobody is signed out. Without `User.Read.All` the Add member dialog also says "Directory search is unavailable", and a member can still be added by pasting the object ID |
| The Web host's identity is in the same tenant as `AzureAd__TenantId` | Graph answers only for the identity's own tenant: in another one the service principal isn't found and every write is refused. The host checks the tenant at start-up only for the Azure CLI and certificate credentials, not for a managed identity |
| People get their app roles assigned to them directly, not through a group | The check sees only assignments to the account itself; someone whose role comes through a group is refused and signed out at their first write |

## Session cookie (DOP-125)

The session cookie is `__Host-DevopsApp` (`PlatformSignIn.SessionCookieName`). The Web host's first deploy (DOP-149) comes after DOP-125, so no browser holds the older `.AspNetCore.Cookies` and that deploy signs nobody out.

## Circuit hub origin (DOP-125)

The Web host refuses a connection to its circuit hub (`/_blazor`) from any origin not in `CircuitHub:AllowedOrigins` (`docs/17-code-architecture.md`, "Security patterns in code"). `CircuitHub__AllowedOrigins__*` may also be read by value: it holds the app's public addresses.

| Check | Why |
| --- | --- |
| `CircuitHub__AllowedOrigins__0` is present and is the app's own address, `https://<app-name>.azurewebsites.net`, with nothing after the host, no `:443`, and a custom domain with non-ASCII letters in its punycode form (`xn--...`), as browsers send it; one more numbered entry per other address people open the app at (a custom domain) | Unset, the host refuses to start outside `Development`. An address missing from the list still signs in, but its pages never get their live connection: the hub answers 403 and logs a Warning, at most one a minute |

## Instances (DOP-148)

A sign-out or an Entra refusal is pushed only to the circuits of the instance that saved it (`docs/17-code-architecture.md`, "Stale user in a circuit").

| Check | Why |
| --- | --- |
| One instance only: no scale-out (instance count 1, no autoscale rule) and no deployment slot that uses the same database, until a backplane carries the push between instances | A tab on another instance hears nothing; it stays on screen as signed in until its next operation, reconnect or session end, up to the 8-hour session lifetime |

## Database user (DOP-187)

The `AgentConversations` migration creates the runtime role `devopsapp_runtime`: it reads and writes every table of the `dbo` schema and runs the retention procedure `DeleteExpiredConversation`, and it is denied UPDATE and DELETE on the agent chat's insert-only tables (`ConversationMessages`, `AgentToolCallStarts`, `AgentToolCallResults`, `AgentModelCalls`; `docs/23-agent-chat-design.md` §6). Only the procedure deletes from them, with a whole conversation. A DENY holds only for an identity with no more rights than the role, so the Web host's database user must be in this role and nothing above it.

| Check | Why |
| --- | --- |
| The Web host's managed identity is a contained database user (`CREATE USER [<identity name>] FROM EXTERNAL PROVIDER`, [CREATE USER](https://learn.microsoft.com/sql/t-sql/statements/create-user-transact-sql)) and a member of `devopsapp_runtime` (`ALTER ROLE [devopsapp_runtime] ADD MEMBER [<identity name>]`), both run by the deploy identity after the migrations | Without the membership the host can't read or write; the role exists only once the migrations ran |
| The Web host's user is in no other role and is not the server's Entra admin: `SELECT r.[name] FROM sys.database_role_members m JOIN sys.database_principals r ON r.[principal_id] = m.[role_principal_id] JOIN sys.database_principals u ON u.[principal_id] = m.[member_principal_id] WHERE u.[name] = N'<identity name>'` returns `devopsapp_runtime` alone | A member of `db_owner` or `db_securityadmin` can revoke the DENY ([database-level roles](https://learn.microsoft.com/sql/relational-databases/security/authentication-access/database-level-roles)); a DENY does not apply to object owners, so an identity that maps to `dbo`, such as the server's Entra admin, is never denied ([DENY](https://learn.microsoft.com/sql/t-sql/statements/deny-transact-sql)). Either way the transcript tables stop being insert-only in Azure, whatever the SQL tests prove locally |
| The migrations run as the deploy identity, never as the Web host's | The runtime role can't create tables, roles or procedures |

## Preview states (DOP-139)

The `PreviewNotFinished` migration adds the status `NotFinished` to `PreviewRuns` and the type `PreviewNotFinished` to `Notifications`. A build from before it can't read either value: EF Core's string-to-enum conversion throws `InvalidOperationException` ("Cannot convert string value 'NotFinished' from the database to any value in the mapped 'PreviewRunStatus' enum"), so every page that reads such a row fails, among them the request page, Home and the bell.

| Check | Why |
| --- | --- |
| The build with DOP-139 and the `PreviewNotFinished` migration go out together: the migration runs before the new build serves | The new build writes `NotFinished` rows, which the old constraints refuse |
| A rollback to a build from before DOP-139 runs the migration's `Down` first (`dotnet ef database update MarkAsRun` with the deploy identity), then deploys the old build | `Down` turns `NotFinished` runs into `Failed` / `previews.timed_out` and their notifications into `PreviewFailed`, which the old build reads; skipped, the old build fails on every page that shows one of those rows |

## Verification after a run (DOP-191)

The `RunVerifications` migration adds the tables `RunVerifications`, `RunVerificationChanges` and `RunVerificationStackResources`, and an alternate key on `ChangeRequestRuns` for their foreign key. A build from before it never reads them, and requests it finds in Verified or Failed read as before: both statuses existed already.

| Check | Why |
| --- | --- |
| The build with DOP-191 and the `RunVerifications` migration go out together: the migration runs before the new build serves | Mark as run inserts a verification in its own transaction; without the table every Mark as run fails |
| A rollback to a build from before DOP-191 may run the migration's `Down` (`dotnet ef database update AgentTurnLeases` with the deploy identity), or leave the tables | The old build doesn't read them; `Down` drops them and every verification with them |
| The preview identity needs no new role: its custom role (docs/16 V5) holds `*/read` and `Microsoft.Resources/deployments/whatIf/action`, and `*/read` covers `Microsoft.Resources/deploymentStacks/read` ([Microsoft.Resources permissions](https://learn.microsoft.com/azure/role-based-access-control/permissions/management-and-governance#microsoftresources)). A role narrowed below `*/read` keeps `Microsoft.Resources/deploymentStacks/read` on the environment's resource group | Without it every stack read is refused (`AuthorizationFailed`) and every verification ends as could not verify, never Verified |
| The runtime role needs nothing more: its grant is on the `dbo` schema (DOP-187) | New tables in `dbo` are covered |

## Name check before a request is created (DOP-213, DOP-192)

Create asks the resource provider whether a name unique across Azure is free before it writes anything: a storage account
([storage](https://learn.microsoft.com/rest/api/storagerp/storage-accounts/check-name-availability)), a web app
([App Service](https://learn.microsoft.com/rest/api/appservice/check-name-availability/check-name-availability)), a SQL logical
server ([SQL](https://learn.microsoft.com/rest/api/sql/servers/check-name-availability)) or a key vault
([Key Vault](https://learn.microsoft.com/rest/api/keyvault/keyvault/vaults/check-name-availability)). When the check can't run,
the form says why and no request is created.

| Check | Why |
| --- | --- |
| The host's Azure identity (`Azure:Credential`, the inventory's, not the preview identity) holds, on the subscription of every environment, `Microsoft.Storage/checknameavailability/read`, `Microsoft.Web/checknameavailability/read`, `Microsoft.Sql/checkNameAvailability/action` and `Microsoft.KeyVault/checkNameAvailability/read` ([web](https://learn.microsoft.com/azure/role-based-access-control/permissions/web-and-mobile#microsoftweb), [databases](https://learn.microsoft.com/azure/role-based-access-control/permissions/databases#microsoftsql), [security](https://learn.microsoft.com/azure/role-based-access-control/permissions/security#microsoftkeyvault)). Reader on the subscription covers the three `read` checks (`*/read`, [Reader](https://learn.microsoft.com/azure/role-based-access-control/built-in-roles/general#reader)) but not the SQL one, an action: add it with a custom role on the subscription that holds only `Microsoft.Sql/checkNameAvailability/action` | Each check is a subscription action of its provider. Reader on a resource group, which is all the inventory needs, doesn't cover them, and the preview role can be assigned only to a group. Without one, every Create of that kind says the platform's Azure account lacks the permission and an Admin must grant it |
| The same identity reads storage accounts, web apps, SQL servers and key vaults in each environment's group (Reader on the group already does) | A name Azure reports as taken is free for the request when the resource is in the environment's own group, as a change to an existing stack |

## Review history

- 2026-12-07, general documentation review: "Session cookie" said the first deploy with DOP-125 signs everyone out. Nothing was deployed before DOP-125, so nobody holds the old cookie; the section says so.
