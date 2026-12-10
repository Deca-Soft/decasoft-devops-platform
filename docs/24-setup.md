# Setting up DevopsApp in a new tenant

Date: 2026-12-07 · Status: the steps to run DevopsApp on a developer machine against a new Entra tenant and Azure subscription. Started by DOP-84.

This guide takes you from an empty tenant to the app running on your machine, signed in as its first Admin. Hosting in Azure App Service is in [22-platform-deploy-checklist.md](22-platform-deploy-checklist.md); this guide links to it where the two meet.

Every value below in angle brackets is a placeholder: `<tenant-id>`, `<client-id>`, `<service-principal-id>`, `<subscription-id>`, `<resource-group>`, `<sql-server>`, `<app-name>`. None of them is a secret. Nothing in this setup creates or needs a client secret.

## 1. Prerequisites

| You need | Why |
| --- | --- |
| Windows with PowerShell 7 | The setup script and the commands below are PowerShell 7; the sign-in certificate lives in the Windows certificate store |
| .NET SDK 10.0.405 exactly | `global.json` pins it and allows no roll-forward |
| Azure CLI, signed in with `az login --tenant <tenant-id>` | The setup script reads and writes the registration through it, and the app calls Azure as you through it |
| For step 2, the Application Developer role; no admin role | You become the owner of the registration you create ([delegate app registration permissions](https://learn.microsoft.com/entra/identity/role-based-access-control/delegate-app-roles)). Members without an admin role may often register applications already, but Graph creates the service principal of a single-tenant app for its non-admin owner only with this role ([create a service principal](https://learn.microsoft.com/graph/api/serviceprincipal-post-serviceprincipals)) |
| Cloud Application Administrator, once per registration, for step 2's consent and step 5's first assignment | The lowest admin role that grants consent for sign-in ([grant admin consent](https://learn.microsoft.com/entra/identity/enterprise-apps/grant-admin-consent)); an owner of the service principal may assign people too ([assign users](https://learn.microsoft.com/entra/identity/enterprise-apps/assign-user-or-group-access-portal)) |
| Privileged Role Administrator, only for step 4's Microsoft Graph application permissions | Cloud Application Administrator cannot consent to them ([grant admin consent](https://learn.microsoft.com/entra/identity/enterprise-apps/grant-admin-consent)) |
| SQL Server 2022 (Express is enough) with Windows authentication | The app's database |
| Reader on each Azure resource group the inventory should scan | Step 8 |
| For the Azure CLI account, on the subscription of every environment, `Microsoft.Storage/checknameavailability/read`, `Microsoft.Web/checknameavailability/read`, `Microsoft.KeyVault/checkNameAvailability/read` and `Microsoft.Sql/checkNameAvailability/action`. Reader there covers the first three; the SQL one is an action Reader lacks, held by Contributor or by a custom role with only that action | The new request form checks names unique across Azure (storage accounts, web apps, SQL servers, key vaults) before it creates a request; each check is a subscription action (docs/22) |
| The repository cloned; run every command from its root | Paths below are relative to it |

## 2. Create the app registrations and their roles

DevopsApp has one app registration per environment, so development redirect URIs and developer certificates never reach a hosted one ([redirect URI best practices](https://learn.microsoft.com/entra/identity-platform/reply-url)):

| Environment | Registration | `-RedirectBaseUrl` | Sign-in credential |
| --- | --- | --- | --- |
| Local development, every developer | `DevopsApp-local` (the default) | `https://localhost` (the default) | Each developer's certificate (step 6) |
| App Service, one per app | `DevopsApp-<app-name>` | `https://<app-name>.azurewebsites.net` | The app's managed identity (step 6) |

The script `tools/setup/Set-AppRegistration.ps1` creates or updates one registration per run:

- the registration, single-tenant, tagged `DevopsApp`;
- the five app roles, from `tools/setup/app-roles.json`, with fixed ids;
- the Microsoft Graph delegated permissions `openid` and `profile`, the only ones sign-in asks for, so an admin can consent to them (below);
- the web redirect URIs and the front-channel logout URL (step 3);
- the service principal (the "enterprise application"), which holds the role assignments, with assignment required (below).

It changes only what differs, asks before each change, and prints what it did. A second run prints `No changes.`, followed by the configuration values. It never creates, reads or prints a client secret or a certificate.

First see what it would do. `-WhatIf` only reads:

```powershell
./tools/setup/Set-AppRegistration.ps1 -TenantId <tenant-id> -WhatIf
```

Then run it for real, and answer `Y` to each change or `A` for all of them:

```powershell
./tools/setup/Set-AppRegistration.ps1 -TenantId <tenant-id>
```

For an App Service, the same with that app's name and URL:

```powershell
./tools/setup/Set-AppRegistration.ps1 -TenantId <tenant-id> -DisplayName DevopsApp-<app-name> -RedirectBaseUrl https://<app-name>.azurewebsites.net
```

It ends with the values step 8 needs (for App Service, docs/22 names the same settings):

```text
Configuration values (identifiers, not secrets):
  AzureAd:TenantId               <tenant-id>
  AzureAd:ClientId               <client-id>
  EntraCheck:ServicePrincipalId  <service-principal-id>
  Azure:TenantId                 <tenant-id>
```

What a rerun leaves alone, so a change made by hand is not undone without notice:

| It finds | It does |
| --- | --- |
| A registration with the name but without the `DevopsApp` tag | Stops and changes nothing: a name alone does not prove the registration is DevopsApp's. Display names are not unique, and the search ignores case |
| A DevopsApp role whose value, member types or enabled state differs from `app-roles.json` | Stops with a conflict and changes nothing; `-ApplyRoleChanges` sets the role back |
| A front-channel logout URL already set to something else | Leaves it and prints a note |
| Roles and redirect URIs it does not manage | Leaves them and prints a note |

A registration made by hand, or by the script before it tagged its registrations, has no tag yet: this includes an existing `DevopsApp-local`. Run the script on it once with `-ClientId <client-id>`, the registration's Application (client) ID from App registrations, Overview. That run adds the tag; later runs find the registration by name.

The roles are these. The app compares the **value** of each, case-sensitively, with the `roles` claim of the sign-in token (`AppRoles` in the code). The ids are the same in every tenant and every registration.

| Value | Display name | Id | Allows today |
| --- | --- | --- | --- |
| `Admin` | Administrators | `8b8590fa-3241-4545-a45f-aa617291d8db` | Inventory: every resource group, "Scan now", approving the removals the deletion guard holds. Projects: the page, members and environments. Requests: reads every request and its previews, approves or rejects one it did not make, downloads approved scripts, creates, previews and submits its own requests in any project, and cancels any open request |
| `Approver` | Approvers | `35470d90-76c5-42b4-b765-4fb4d22f5044` | Inventory: every resource group mapped to a project's environment. Requests: reads every request and its previews, approves or rejects one it did not make, downloads approved scripts, and creates, previews, submits and cancels its own requests in any project |
| `BackupApprover` | Backup approvers | `58ee4846-daeb-4656-aac5-a07350c342ec` | The same as `Approver` |
| `Requester` | Requesters | `50950409-54b6-42b4-9f8f-bc608e6ff088` | Inventory: the resource groups of their projects' environments. Requests: creates, previews, submits and cancels their own requests in their projects, reads every request of those projects, and downloads the scripts of their own approved requests |
| `Viewer` | Viewers | `7d2afccf-8f9c-48ee-bace-60e80230c8af` | Inventory: the resource groups of their projects' environments. No requests |

The code holds these rules in `AuthorizationTable` (`src/Decasoft.DevOpsPlatform.Application/Security/RoleAuthorizer.cs`) and `VisibilityTable` (`VisibleScopeResolver.cs` in the same folder). Someone with several roles gets the union of them.

**Assignment required.** The script sets "Assignment required" on the service principal, so only people assigned one of these roles can sign in ([restrict an app to a set of users](https://learn.microsoft.com/entra/identity-platform/howto-restrict-your-app-to-a-set-of-users)). Two things follow:

- Nobody can consent to the app for themselves, even where the tenant lets users consent. Until an admin grants consent for the registration (below), every sign-in stops at "Need admin approval".
- Entra refuses an account without a role at sign-in, with AADSTS50105, before the app sees it. That includes you, until step 5. Only a Global Administrator gets past without a role, and then sees the app's "Access denied".

On a service principal that already exists, turning on "Assignment required" needs its owner or a Cloud Application Administrator ([restrict an app to a set of users](https://learn.microsoft.com/entra/identity-platform/howto-restrict-your-app-to-a-set-of-users)). The script's change fails for anyone else.

**Grant consent for sign-in.** Once per registration, after the script, a Cloud Application Administrator grants consent for everyone in the tenant to the two permissions the script declared, sign-in and the basic profile. Either in the Entra admin center: App registrations, the registration, API permissions, **Grant admin consent for** your tenant ([grant admin consent](https://learn.microsoft.com/entra/identity/enterprise-apps/grant-admin-consent)). Or from PowerShell, signed in with `az login --tenant <tenant-id>` ([az ad app permission](https://learn.microsoft.com/cli/azure/ad/app/permission)):

```powershell
az ad app permission admin-consent --id <client-id>
```

Options:

| Parameter | Use it when |
| --- | --- |
| `-DisplayName <name>` | Another environment, or another name than `DevopsApp-local`. ASCII letters, digits, spaces, `-`, `_` and `.` only: on Windows `az` runs through `cmd`, which would act on `&` or `\|` in the name |
| `-ClientId <client-id>` | The registration has no `DevopsApp` tag yet, or several registrations share the display name. The script stops and asks for it in both cases |
| `-RedirectBaseUrl <url>, <url>` | The environment is not `https://localhost` (step 3) |
| `-LogoutUrl <url>` | A new registration's front-channel logout URL should not be `<first base URL>/signout-oidc` |
| `-ApplyRoleChanges` | A DevopsApp role was changed by hand and should be set back |
| `-Confirm:$false` | The run cannot ask, as in a pipeline: it then changes without asking. Without it, a run that cannot ask stops before the first change |

**Check.** Run the `-WhatIf` command again: each section reads `no changes`, and the line `No changes.` comes just before the configuration values. In the [Entra admin center](https://entra.microsoft.com), App registrations, the registration, App roles lists the five roles; Enterprise applications (clear the filters, step 5), the registration, Properties shows "Assignment required?" set to Yes. App registrations, the registration, API permissions lists `openid` and `profile` under Microsoft Graph, each with the status "Granted for" your tenant.

## 3. Redirect URIs

Entra sends people back to the app only at a registered redirect URI. For each base URL in `-RedirectBaseUrl` the script registers two, on the Web platform:

| Redirect URI | Used for |
| --- | --- |
| `<base URL>/signin-oidc` | Returning from sign-in |
| `<base URL>/signout-callback-oidc` | Returning from sign-out |

It sets the front-channel logout URL to `<first base URL>/signout-oidc` when the registration has none, and turns off the implicit grant: the app signs in with the authorization code flow.

Each registration holds one environment's URLs: `https://localhost` in `DevopsApp-local`, and `https://<app-name>.azurewebsites.net` in that App Service's registration. The script refuses `localhost` and a hosted URL in one run, and a URL of the other kind than the registration's existing redirect URIs, such as a rerun on an App Service's registration without `-RedirectBaseUrl`. Give several base URLs only for one environment reached at several addresses, such as a custom domain beside `<app-name>.azurewebsites.net`.

`https://localhost` covers every local port: Entra ignores the port of a `localhost` redirect URI ([redirect URI restrictions](https://learn.microsoft.com/entra/identity-platform/reply-url#localhost-exceptions)). For App Service, [docs/22](22-platform-deploy-checklist.md) lists the sign-in settings the host must carry there.

**Check.** App registrations, the registration, Authentication: the Web platform lists only this environment's URIs, and both implicit grant boxes are cleared.

## 4. Microsoft Graph permissions

The app calls Microsoft Graph before every write action, to check that the person's account still exists, is enabled and holds the role (the Entra ID account check). It also calls Graph to search people in Add member on Projects. It calls Graph **as its Azure identity** (`Azure:Credential`, step 8), never as the app registration, so the permissions belong to that identity. The app registrations need no permission beyond the `openid` and `profile` that step 2 declares for sign-in.

| `Azure:Credential` | Who calls Graph | What to grant |
| --- | --- | --- |
| `AzureCli` (local development, this guide) | You, through Azure CLI | Nothing. A member account reads users and app role assignments by default; a guest account cannot |
| `CertificateFromUserStore` (local tests with a test service principal) | The test service principal | `User.Read.All` and `Application.Read.All`, application permissions, with admin consent (below) |
| `ManagedIdentity` (App Service) | The user-assigned managed identity | The same two; see [docs/22](22-platform-deploy-checklist.md), "Entra ID check before write actions" |

`User.Read.All` covers the people search as well ([list users](https://learn.microsoft.com/graph/api/user-list)). `Application.Read.All` lets the check read the app's roles and their assignments.

To grant them to a test service principal: in the Entra admin center, App registrations, open **the test service principal's registration** (not `DevopsApp-local`), API permissions, Add a permission, Microsoft Graph, Application permissions. Select `User.Read.All` and `Application.Read.All`, add them, then select **Grant admin consent for** your tenant.

**Check.** The Status column shows "Granted for" your tenant on both rows.

## 5. Assign the first Admin

Roles are assigned on the service principal of each registration, to each person **directly**: an assignment on `DevopsApp-local` does not carry over to an App Service's registration. The account check sees only direct assignments: someone whose role comes through a group is refused and signed out at their first write.

Assignment is required (step 2), so Entra refuses your own sign-in until you hold a role. A Cloud Application Administrator, or an owner of the service principal, assigns it ([assign users](https://learn.microsoft.com/entra/identity/enterprise-apps/assign-user-or-group-access-portal)).

In the Entra admin center:

1. Open Enterprise applications. The list starts filtered to "Application type == Enterprise Applications", which hides any app without the integrated-app tag, as a registration created outside the portal may be. **Clear the filters**, then search for the registration by name, such as `DevopsApp-local`.
2. Open it, then Users and groups, Add user/group.
3. Pick the person, pick the role `Admin`, and select Assign.

The same from PowerShell, for yourself:

```powershell
$sp = az ad sp show --id <client-id> --query id -o tsv
$me = az ad signed-in-user show --query id -o tsv
@{ principalId = $me; resourceId = $sp; appRoleId = '8b8590fa-3241-4545-a45f-aa617291d8db' } | ConvertTo-Json | Set-Content first-admin.json
az rest --method POST --uri "https://graph.microsoft.com/v1.0/servicePrincipals/$sp/appRoleAssignedTo" --headers Content-Type=application/json --body '@first-admin.json'
Remove-Item first-admin.json
```

The role reaches the app in the sign-in token, so a person signed in before the assignment must sign out and in again.

**Check.** Users and groups lists the person with the role `Admin`, or:

```powershell
$sp = az ad sp show --id <client-id> --query id -o tsv
az rest --method GET --uri "https://graph.microsoft.com/v1.0/servicePrincipals/$sp/appRoleAssignedTo" --query "value[].{name:principalDisplayName, type:principalType, role:appRoleId}" -o table
```

The row shows type `User` and the Admin role id.

## 6. Sign-in certificate

The app redeems the sign-in code with a client credential. Only `DevopsApp-local` holds developer certificates. An App Service registration gets none: there the credential is the Web host's user-assigned managed identity, named in the setting `AzureAd:ClientCredentials` and added to that registration as a federated identity credential. [docs/22](22-platform-deploy-checklist.md), "Sign-in (Entra ID)", gives the setting's shape and the credential's issuer, subject and audience ([configure an application to trust a managed identity](https://learn.microsoft.com/entra/workload-id/workload-identity-federation-config-app-trust-managed-identity)).

Locally the credential is a certificate whose private key stays in your Windows certificate store; `appsettings.Development.json` already names it by subject, `CN=DevopsApp-local-dev`, in `CurrentUser/My`. You create it once per machine and upload only its public part:

```powershell
$cert = New-SelfSignedCertificate -Subject 'CN=DevopsApp-local-dev' -CertStoreLocation 'Cert:\CurrentUser\My' `
  -KeyExportPolicy NonExportable -KeySpec Signature -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 `
  -NotAfter (Get-Date).AddMonths(12)
Export-Certificate -Cert $cert -FilePath DevopsApp-local-dev.cer
```

The `.cer` file holds the public key only. In the Entra admin center, App registrations, `DevopsApp-local`, Certificates & secrets, Certificates, Upload certificate, choose the file, then delete it. See [create a self-signed certificate](https://learn.microsoft.com/entra/identity-platform/howto-create-self-signed-certificate).

Keep one certificate with that subject in `CurrentUser\My`. When it expires, create a new one and upload it the same way.

**Check.** Certificates & secrets, Certificates, lists one certificate with its expiry date. Step 9's sign-in proves it works.

## 7. Local database

The app keeps its data in SQL Server. Migrations create the database and its tables. They never run when the app starts.

```powershell
dotnet tool install --global dotnet-ef --version 10.*
$db = 'Server=<sql-server>;Database=DecasoftDevOpsPlatformDb;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True'
dotnet ef database update --project src/Decasoft.DevOpsPlatform.Infrastructure.Persistence --connection $db
```

`<sql-server>` is your instance, for example `.\SQLEXPRESS`. Always pass `--connection`: without it the tools try a placeholder server and fail. The connection uses Windows authentication, so it holds no password ([EF Core tools](https://learn.microsoft.com/ef/core/cli/dotnet)).

**Check.** `dotnet ef migrations list --project src/Decasoft.DevOpsPlatform.Infrastructure.Persistence --connection $db` lists every migration, none marked `(Pending)`.

## 8. Local configuration

`appsettings.Development.json` is committed and holds the original tenant's sign-in identifiers. Leave it as it is and give your values as environment variables of the PowerShell session that runs the app. Environment variables override the JSON file; `__` stands for `:` in a key ([configuration in ASP.NET Core](https://learn.microsoft.com/aspnet/core/fundamentals/configuration/)). None of these values is a secret.

```powershell
$env:AzureAd__TenantId = '<tenant-id>'
$env:AzureAd__ClientId = '<client-id>'
$env:ConnectionStrings__platformdb = 'Server=<sql-server>;Database=DecasoftDevOpsPlatformDb;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True'
$env:Azure__Credential = 'AzureCli'
$env:Azure__TenantId = '<tenant-id>'
$env:EntraCheck__ServicePrincipalId = '<service-principal-id>'
```

| Setting | What it does | Required |
| --- | --- | --- |
| `AzureAd:TenantId`, `AzureAd:ClientId` | The tenant people sign in to and the registration's client ID, from step 2 | Yes |
| `AzureAd:Instance` and the sign-in certificate | Microsoft's sign-in host, and the certificate of step 6 by its subject | Already in `appsettings.Development.json` |
| `ConnectionStrings:platformdb` | The database of step 7; the app stops at start without it | Yes |
| `Azure:Credential` | How the app calls Azure and Graph: `AzureCli` locally. It defaults to `None`, and then every inventory scan fails at once, in a few milliseconds. The same account checks names unique across Azure, with the subscription-level permissions of step 1 | Yes |
| `Azure:TenantId` | The tenant Azure CLI signs in to; it must equal `AzureAd:TenantId` while `EntraCheck:ServicePrincipalId` is set | With `Azure:Credential` |
| `EntraCheck:ServicePrincipalId` | The service principal's object ID, from step 2. Unset, the account check before write actions is off and the app logs that at start | Locally no; outside `Development` yes |
| `Inventory:ResourceGroups:<n>:SubscriptionId`, `Inventory:ResourceGroups:<n>:ResourceGroup` | Extra resource groups to scan, `<n>` counting from 0 | No |
| `Inventory:ScanOnStart` | `false` stops the scan the app runs at start; the default is `true` | No |
| `Azure:Preview:Credential` | How the preview job signs in to Azure for what-if, as its own identity, never `Azure:Credential`'s: `CertificateFromUserStore` (a test service principal) or `ManagedIdentity`. It defaults to `None`, and then every preview fails as `previews.identity_unavailable` | Locally no; outside `Development` yes |
| `Azure:Preview:ClientId` | Client ID of that service principal or managed identity; never the one `Azure:ClientId` names | With `Azure:Preview:Credential` |
| `Azure:Preview:TenantId` | The service principal's tenant; it must equal `AzureAd:TenantId`. A managed identity takes none | For `CertificateFromUserStore` |
| `Azure:Preview:CertificateThumbprint` | Thumbprint of the service principal's certificate in `CurrentUser\My`, its private key not exportable (Windows) | For `CertificateFromUserStore` |
| `Previews:LeaseDuration`, `Previews:LeaseRenewAfter` | The preview job's lease: how long another instance waits for a pass whose process died (default 10 minutes; 1 minute to 1 day), and how often a pass renews it and a held lease is tried again (default 1 minute; 5 seconds to half the duration) | No |
| `CircuitHub:AllowedOrigins:<n>` | The https origins the browser may open the app's live connection from, `<n>` counting from 0: the app's own address written as browsers send it: scheme and host, a port only when it is not 443, nothing after it, and an internationalized host in its punycode form (`xn--...`), such as `https://<app-name>.azurewebsites.net`. Unset in `Development`, the app accepts the address it is opened at; set there, only the listed addresses | Locally no; outside `Development` yes |

**What the inventory scans.** From DOP-86 on, the inventory scans the resource group of every project environment, plus each group in `Inventory:ResourceGroups`; an Admin adds environments on the Projects page. Before DOP-86, it scans only `Inventory:ResourceGroups`, so at least one entry is needed there. Either way, your Azure CLI account needs Reader on each group.

**What Add and Edit environment list.** From DOP-95 on, these dialogs list the subscriptions and resource groups your Azure CLI account can read through Resource Graph. Reader on a subscription lists it by name with all its groups; Reader on a group alone lists that group, and its subscription by ID when that subscription is not in the list (it can't be read, or the list was cut at 100). Anything not listed can still be typed.

```powershell
$env:Inventory__ResourceGroups__0__SubscriptionId = '<subscription-id>'
$env:Inventory__ResourceGroups__0__ResourceGroup = '<resource-group>'
```

**Check.** The app starts (step 9). It refuses to start, with a message naming the setting, when:

- `ConnectionStrings:platformdb` is missing;
- `AzureAd:TenantId` or `AzureAd:ClientId` is not a GUID, or the certificate list is empty;
- `Azure:Credential` is set and `Azure:TenantId` is not;
- `EntraCheck:ServicePrincipalId` is set while `Azure:Credential` is unset, or while `Azure:TenantId` differs from `AzureAd:TenantId`;
- an `Inventory:ResourceGroups` entry has no valid subscription ID or group name;
- `Azure:Preview:Credential` is unset outside `Development`;
- `Azure:Preview:Credential` is set without `Azure:Preview:ClientId` or with the client ID of `Azure:ClientId`, as `CertificateFromUserStore` without `Azure:Preview:TenantId` or `Azure:Preview:CertificateThumbprint`, or with an `Azure:Preview:TenantId` other than `AzureAd:TenantId`;
- `Previews:LeaseDuration` or `Previews:LeaseRenewAfter` is out of its range;
- `CircuitHub:AllowedOrigins` is empty outside `Development`, or one of its entries is empty, is not an https origin, names port 443, or holds a host that is not ASCII (the message gives the form to write).

These gaps never stop it:

- without `Azure:Credential`, every scan fails;
- without the subscription-level name-check permissions of step 1, the new request form says the name couldn't be checked because the platform's Azure account lacks the permission, and Create refuses the request;
- without `Azure:Preview:Credential` (allowed only in `Development`), every preview fails;
- without `EntraCheck:ServicePrincipalId`, the account check before write actions is off (allowed only in `Development`);
- with no group to scan, the Inventory page says "Not configured";
- `appsettings.Development.json` holds the original tenant's IDs, so a forgotten `AzureAd:TenantId` or `AzureAd:ClientId` shows up only at sign-in (step 9).

## 9. Run the app

Once per machine, trust the ASP.NET Core development certificate:

```powershell
dotnet dev-certs https --trust
```

In the PowerShell session that holds step 8's variables, sign in to Azure CLI and start the app:

```powershell
az login --tenant <tenant-id>
dotnet run --project hosts/Decasoft.DevOpsPlatform.Hosts.Web --launch-profile https
```

The same settings also work as command-line arguments after `--`, for that run only:

```powershell
dotnet run --project hosts/Decasoft.DevOpsPlatform.Hosts.Web --launch-profile https -- --Azure:Credential=AzureCli --Azure:TenantId=<tenant-id>
```

Open `https://localhost:7082` and sign in with the account you made Admin in step 5.

**Check.**

| You see | It means |
| --- | --- |
| The app's home page, with Inventory and Projects in the navigation | Sign-in, the certificate and the Admin role work |
| An Entra error page saying you are not assigned to a role for the application (AADSTS50105) | The account has no app role on this registration: step 5, then sign in again |
| An Entra page saying "Need admin approval" (AADSTS90094) | Nobody has granted consent for this registration yet: step 2, "Grant consent for sign-in" |
| "Access denied" after sign-in | A Global Administrator without an app role: Entra lets them past "Assignment required". Step 5, then sign out and in again |
| An Entra error page saying your account does not exist in the tenant and cannot access the application (AADSTS50020) | `AzureAd:TenantId` and `AzureAd:ClientId` still hold the original tenant's values from `appsettings.Development.json`, so sign-in went to that tenant: step 8, in this session |
| An Entra error page saying the application was not found in the directory (AADSTS700016) | `AzureAd:TenantId` is yours but `AzureAd:ClientId` is still the original one: step 8 ([error codes](https://learn.microsoft.com/entra/identity-platform/reference-error-codes)) |
| An Entra error page about the redirect URI (AADSTS50011) | The URL you opened is not registered: step 3 |
| The app's "Sign-in failed" page, after you signed in at Microsoft | The app could not finish the sign-in; its console log line "Sign-in failed with ..." names the reason. Check the certificate first: step 6 |
| Inventory, Scan now: the scan completes | Azure CLI and Reader on the groups work. It needs a group to scan: a project environment from DOP-86 on, and before DOP-86 an `Inventory:ResourceGroups` entry |
| Inventory: "Not configured" | There is no group to scan: step 8, "What the inventory scans" |
| Inventory: every scan fails within a few milliseconds | `Azure:Credential` is unset: step 8 |
| New request, under the name of a storage account, web app, SQL server or key vault: "the platform's Azure account lacks the permission to check names in this subscription" | The Azure CLI account lacks that provider's name-check permission on the environment's subscription: step 1 |
| Projects, Add member: "Directory search is unavailable" | Graph refused the search: step 4 |

## 10. Internal Agent API registrations (agent chat)

The agent chat's Agents host calls the Web host's Internal Agent API with an Entra token of its own (docs/23 §3, Layer 1). That token is for a registration of its own, separate from the sign-in registration of step 2. Until `InternalAgent:ClientId` is set, the Web host has no Internal Agent API: every `/internal` address answers 404. Skip this step until the chat is set up.

| Registration | `-Kind` | Who gets a token for it |
| --- | --- | --- |
| `DevopsApp Internal Agent API <app-name>`, one per App Service | `Hosted` (the default) | The Agents host's managed identity, through the app role `Agents.CatalogCaller` (applications only) |
| `DevopsApp Internal Agent API - Development`, one per tenant | `Development` | A developer's own Azure CLI sign-in, through the delegated scope `Agents.DevCaller`; only on their machine, in `Development` |

The script `tools/setup/Set-InternalApiRegistration.ps1` creates or updates one per run, with the conventions of step 2: tagged `DevopsApp`, `-WhatIf` only reads, it asks before each change, a second run prints `No changes.`, and it never creates, reads or prints a secret or a certificate. Both registrations are single-tenant, issue v2.0 access tokens (`requestedAccessTokenVersion` 2, so the token's audience is the client ID, never the app ID URI) and have the app ID URI `api://<client id>`. Their service principals require an assignment, so Entra issues a token only to a principal assigned to them ([require an app role assignment](https://learn.microsoft.com/entra/agent-id/control-user-access-agents#require-an-app-role-assignment)). The hosted one also adds the `idtyp` optional claim to access tokens, so the Web host can tell an app token from a person's ([optional claims](https://learn.microsoft.com/entra/identity-platform/optional-claims-reference#v10-and-v20-optional-claims-set)); it has no delegated scope and pre-authorizes no client. The development one has one scope only an admin can consent to, and pre-authorizes Azure CLI (its client ID is the same in every tenant) for that scope alone ([preAuthorizedApplication](https://learn.microsoft.com/graph/api/resources/preauthorizedapplication?view=graph-rest-1.0)). Anything on an existing registration that would widen who gets a token (another scope, role, pre-authorized client, redirect URI or app ID URI) stops the script before it changes anything.

For each App Service:

```powershell
./tools/setup/Set-InternalApiRegistration.ps1 -TenantId <tenant-id> -DisplayName 'DevopsApp Internal Agent API <app-name>' -WhatIf
./tools/setup/Set-InternalApiRegistration.ps1 -TenantId <tenant-id> -DisplayName 'DevopsApp Internal Agent API <app-name>'
```

Then give the Agents host's managed identity the app role `Agents.CatalogCaller` on that registration's service principal ([assign an app role to a managed identity](https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/assign-app-role-managed-identity-azure-cli)). A role change reaches the identity's tokens only when its cached token expires, which can take hours.

For development, once per tenant; then each developer who runs the chat locally is assigned to its service principal (Enterprise applications, the registration, Users and groups, Add user):

```powershell
./tools/setup/Set-InternalApiRegistration.ps1 -TenantId <tenant-id> -Kind Development
```

Each ID goes into one setting of the Web host. On a developer's machine it is set as in step 8. On App Service none is set by hand: every app setting there comes from the `appservice-private` blueprint, whose run replaces the whole list ([22](22-platform-deploy-checklist.md)), and `appservice-private.v1` holds none of these. They arrive as a new version of the blueprint when the Agents host goes to the cloud.

| Setting | Value | Where |
| --- | --- | --- |
| `InternalAgent:TenantId` | The tenant ID, the same as `AzureAd:TenantId` | Every host that serves the chat |
| `InternalAgent:ClientId` | The hosted registration's client ID; it turns the Internal Agent API on | Every host that serves the chat, Development included |
| `InternalAgent:AgentsObjectId` | The Agents host managed identity's **object (principal) ID**, not its client ID: the token carries it as `oid` (`principalId` in `az identity show`) | App Service |
| `InternalAgent:DevelopmentClientId` | The development registration's client ID | `Development` only, on a developer's machine |
| `InternalAgent:DevelopmentCallerObjectIds:0` | The developer's own object ID (`az ad signed-in-user show --query id`) | `Development` only, on a developer's machine |

The Web host refuses to start with either development setting outside `Development` or on App Service (`WEBSITE_SITE_NAME` set), and with an `InternalAgent:TenantId` other than the sign-in tenant.

## 11. Step-up verification (MFA on each approval)

Approving a request sends the approver to Microsoft to sign in again with a second factor, every time, whatever the session's age ([12](12-security-overview.md) "Sign-in and step-up verification"). The app asks Entra ID for a fresh sign-in (`prompt=login`, [authorization request](https://learn.microsoft.com/entra/identity-platform/v2-oauth2-auth-code-flow#request-an-authorization-code)) and accepts the approval only when that sign-in's ID token carries `amr` with `mfa` and an `auth_time` under five minutes old. A v2.0 ID token carries neither claim until the registration asks for it ([optional claims reference](https://learn.microsoft.com/entra/identity-platform/optional-claims-reference)), and whether Entra ID asks the second factor is the tenant's setting. Both are done by a person in the tenant; the setup script does not do them yet.

**1. The two optional claims**, on each sign-in registration of step 2 (`DevopsApp-local` and each hosted one), by an owner of the registration: Entra admin center, App registrations, the registration, Token configuration, **Add optional claim**, token type **ID**, tick `auth_time` and `amr`, Add ([configure optional claims](https://learn.microsoft.com/entra/identity-platform/optional-claims#amr-claim)). The manifest then reads:

```json
"optionalClaims": {
    "idToken": [
        { "name": "auth_time", "essential": false },
        { "name": "amr", "essential": false }
    ]
}
```

Without `auth_time` the verification fails and the approver is told it didn't finish (the log names `StepUpWithoutAuthTime`); without `amr` every approval is refused as having no second factor.

**2. A second factor at that sign-in.** The approvers need one of two settings:

- Without Microsoft Entra ID P1: security defaults turned off and per-user MFA set to **Enforced** for each approver; Microsoft documents per-user MFA for tenants that use neither security defaults nor Conditional Access ([per-user MFA](https://learn.microsoft.com/entra/identity/authentication/howto-mfa-userstates)), with **Remember multifactor authentication on trusted devices** off, or Entra ID may skip the phone prompt ([reauthentication prompts](https://learn.microsoft.com/entra/identity/authentication/concepts-azure-multi-factor-authentication-prompts-session-lifetime)).
- With P1: a Conditional Access policy that requires MFA for the approvers with sign-in frequency **Every time**, the way Microsoft documents to force a fresh second factor every time ([sign-in frequency](https://learn.microsoft.com/entra/identity/conditional-access/concept-session-lifetime#user-sign-in-frequency)). The app does not use Conditional Access authentication context yet, and P1 is only for a separate test tenant (16 V15).

Security defaults are not enough: they ask ordinary users for a second factor only when Microsoft decides it is necessary, not at each sign-in ([security defaults](https://learn.microsoft.com/entra/fundamentals/security-defaults#enforced-security-policies)), so an approval can be refused as having no second factor. `prompt=login` makes Entra ID ask for the password again; whether it also asks for the second factor is Entra ID's decision under these settings, so check it below.

**Check**, with the person who approves present: sign in, open a submitted request, Approve, confirm. Microsoft asks for the password and then the Authenticator (or the other method registered); back on the request, the dialog opens again and says you're back from Microsoft; confirm, and the request reads Approved. If instead the page says Microsoft didn't report a second factor and offers **Verify again**, step 1's `amr` or step 2 is missing.

## 12. Run the agent chat locally (Claude subscription)

The chat needs a second process next to the Web host: the Agents host (`hosts/Decasoft.DevOpsPlatform.Hosts.Agents`). It takes each message from the Web host's Internal Agent API and answers it through the `claude` CLI (Claude Code) on your own Claude subscription, with Claude Code's built-in **Concise** output style ([docs/23](23-agent-chat-design.md) §8.2). Nothing in DevopsApp reads, stores or sends your Claude sign-in.

**Once per machine.**

1. Install Claude Code and sign in with your Claude subscription: run `claude`, type `/login`, finish the sign-in in the browser, then `/exit`. `claude --version` shows the version; the host was built against 2.1.337.
2. Step 10, Development: the development registration exists and your account is assigned to it.

**The Web host.** In the PowerShell session of step 8, besides its variables (the client IDs come from step 10's script output, your object ID from `az ad signed-in-user show --query id -o tsv`):

```powershell
$env:InternalAgent__TenantId = '<tenant-id>'
$env:InternalAgent__ClientId = '<hosted registration client-id>'
$env:InternalAgent__DevelopmentClientId = '<development registration client-id>'
$env:InternalAgent__DevelopmentCallerObjectIds__0 = '<your object-id>'
az login --tenant <tenant-id>
dotnet run --project hosts/Decasoft.DevOpsPlatform.Hosts.Web --launch-profile https
```

**The Agents host**, in a second PowerShell session. It gets its token for the Internal Agent API from the same Azure CLI sign-in, and calls the Web host at `https://localhost:7082/` (`InternalAgent:WebBaseUrl` in its `appsettings.Development.json`):

```powershell
$env:InternalAgent__DevelopmentClientId = '<development registration client-id>'
dotnet run --project hosts/Decasoft.DevOpsPlatform.Hosts.Agents
```

By default it uses your Claude Code sign-in (`Claude:Credential:Kind` `ClaudeCli`, nothing to set). To use a subscription token instead, run `claude setup-token`, then keep the token in the host's user-secrets, never in a file of the repository or a command line others can read:

```powershell
dotnet user-secrets set <key> <value> --project hosts/Decasoft.DevOpsPlatform.Hosts.Agents
```

once for each of the two settings.

| Setting | Value |
| --- | --- |
| `Claude:Credential:Kind` | `ClaudeCliToken` |
| `Claude:Credential:Secret` | The text `claude setup-token` printed |

PowerShell's PSReadLine saves every typed command to a history file: run `Set-PSReadLineOption -HistorySaveStyle SaveNothing` in that session before the second command.

An `ANTHROPIC_API_KEY` in your environment does no harm: the host removes every `ANTHROPIC_*` variable and `CLAUDE_CODE_OAUTH_TOKEN` from the CLI's environment before it starts it.

**Use it.** Open `https://localhost:7082/requests/new`. The page opens on **Ask the assistant**; **Fill in the form** switches to the form. Ask, for example, "Which projects can I see?", "What blueprints can I request for billing dev?", "List the resources in billing dev" or "How does billing dev differ from billing test?".

**Check.**

| You see | It means |
| --- | --- |
| The page has no **Ask the assistant** button | The Web host has no `InternalAgent:ClientId`, or `Agent:Enabled` is `false` |
| The Agents host logs `Claimed turn …`, then `The claude CLI session started with output style Concise`, and the reply appears on the page | Everything works. If the style logged is not `Concise`, tell Claude: the prompt's own style section is the fallback (DOP-161 comment 10186) |
| "The assistant hasn't picked up your message yet" | The Agents host is not running, or its claims fail: its log says why. `The claim failed with AuthenticationFailedException` or `CredentialUnavailableException`: run `az login --tenant <tenant-id>`. `HttpRequestException`: the Web host is not at `InternalAgent:WebBaseUrl`. `refused the claim with … (401)` or `(403)`: the Web host's development settings above, or your assignment in step 10 |
| "The assistant's sign-in to Claude was refused" | Claude Code is not signed in: run `claude` and `/login` again (or `claude setup-token` for the token kind) |
| "The assistant is busy" | Your subscription's usage limit or Anthropic's rate limit: try again later |
| The Agents host stops at start with `Claude:Credential:Kind ClaudeCli is only for Development` | It was started outside `Development`: use `dotnet run` as above, whose launch profile sets it |
| The Agents host stops at start saying the `ApiKey` kind is refused | The Console kind waits for the chat's spend limits (DOP-188, DOP-189) |

## 13. Platform execution: the deployment identity and its role (DOP-170)

Run lets the platform deploy an approved request itself (phase 3). It is off on a new installation: an Admin turns it on in
**Settings** (`/settings`), with a reason and a fresh verification with Microsoft (step 11). Turning it on grants nothing in
Azure. The platform deploys with an identity of its own, `Azure:Execution`, never the inventory's (`Azure:ClientId`) or the
preview's (`Azure:Preview`); the host refuses to start when it names either. The exception is `AzureCli` in `Development`, where
runs, previews' reads and the inventory may all be the developer. Until it is set, every Run stops before Azure with
"the platform's deployment identity couldn't sign in", nothing changes, and Mark as run keeps working as before.

What Run does: it checks the request (the bundle hash again, the approvals counted again, a fresh what-if against the approved
preview) and that the identity gets a token, then queues the run and returns. The preview job (the same hosted service and lease as
the previews, [background tasks with hosted services](https://learn.microsoft.com/aspnet/core/fundamentals/host/hosted-services))
sends the stack with `WaitUntil.Started`, tagged with the run's key, and reads its `provisioningState` every 15 seconds until
Azure ends it ([CreateOrUpdateAsync](https://learn.microsoft.com/dotnet/api/azure.resourcemanager.resources.deploymentstacks.deploymentstackcollection.createorupdateasync),
[ProvisioningState](https://learn.microsoft.com/dotnet/api/azure.resourcemanager.resources.deploymentstacks.deploymentstackdata.provisioningstate)).
A restarted job finds its deployment by that tag and follows it instead of sending it again. The deployment client sends each
call once, without the SDK's retries ([RetryOptions.MaxRetries](https://learn.microsoft.com/dotnet/api/azure.core.retryoptions.maxretries)),
and a send that fails is checked against the tag before it counts as refused. Once sent, the run is only followed: a platform
release that changes what the version would rebuild to, or a read that fails, never ends it as "nothing reached Azure". The page
shows each step as it happens, pushed to it: queued, sending, Azure deploying, and the end:

| Azure's answer | The request |
| --- | --- |
| The deployment succeeded | Run; the check after the run follows, as after Mark as run |
| The deployment ran and failed | Failed, with Azure's error code; Retry and the fix path apply |
| Before the send, Azure refused the read or the send (a 4xx such as `AuthorizationFailed` from a missing role), or the identity couldn't sign in | Approved again at once; nothing reached Azure, and Run or Mark as run is offered again |
| No answer before the run's two hours end | Approved if no pass of the job took the run; otherwise Run, and the check after it settles what Azure holds |

Verify again is not offered while the run is queued or deploying; once its two hours end, it is offered again even before the job
records the end. When the end queues the check after the run, that check replaces one Verify again queued if it is still open; a run
no pass took queues no check and returns the request to Approved.

**Pending (DOP-216): the setup script doesn't create this identity or grant its role yet, and Claude doesn't create either.**
Sebs, or the Admin who runs the setup, does it once per environment, in the subscription of the environment's resource group:

1. **The identity.** In Azure: a user-assigned managed identity for the web app (for example `id-devopsapp-execution-<env>`),
   attached to the App Service. Locally: an app registration with a certificate in `CurrentUser\My`, as the preview's (step 8),
   or, in `Development` only, the developer's own `az login` (`AzureCli`, below): runs then deploy as that person, with that
   person's roles. One identity per environment, production its own (docs/07 §9).
2. **The role, on the environment's resource group only**, never the subscription. This step doesn't apply to `AzureCli`: runs
   carry that person's own roles, wherever they hold them.
   - **Contributor**, which manages stacks whose deny settings mode is `none`; and
   - **Azure Deployment Stack Owner** when a blueprint's stack uses `denyDelete` or `denyWriteAndDelete`, which needs
     `Microsoft.Resources/deploymentStacks/manageDenySetting/action`
     ([deployment stack built-in roles](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks#built-in-roles),
     [stacks and the CD identity](https://learn.microsoft.com/azure/azure-resource-manager/bicep/validation-deployment-gates#use-deployment-stacks)).
   - A blueprint that attaches user-assigned identities (the App Service blueprint, docs/22) also needs
     `Microsoft.ManagedIdentity/userAssignedIdentities/assign/action` on those identities.
3. **The settings** (none is a secret): `Azure:Execution:Credential` (`ManagedIdentity`, `CertificateFromUserStore` or
   `AzureCli`), `Azure:Execution:ClientId`, and for a certificate `Azure:Execution:TenantId` and
   `Azure:Execution:CertificateThumbprint`. `AzureCli` takes `Azure:Execution:TenantId` only, which must be `AzureAd:TenantId`;
   the host refuses to start when it is missing, or another tenant when the app signs in with Entra (`AzureAd:TenantId`), or when a client ID or thumbprint is given with it. It signs in
   with [AzureCliCredential](https://learn.microsoft.com/dotnet/api/azure.identity.azureclicredential), the account signed in
   with `az login` on that machine, in that tenant: a developer tool credential meant for local development only
   ([authentication best practices](https://learn.microsoft.com/dotnet/azure/sdk/authentication/best-practices)). The web host
   refuses to start with it outside `Development` or on App Service (`WEBSITE_SITE_NAME` set), and the preview identity refuses it
   always. In Azure the execution identity is set up as a managed identity.
4. **Check and record.** `az role assignment list --assignee <client-id> --all --output table` lists only the resource group's
   assignments; record the output with the environment's name (DOP-170 done-when 9). This step doesn't apply to `AzureCli`, whose
   runs carry that person's own roles, wherever they hold them.
5. **Price** (DOP-170 done-when 10): a user-assigned managed identity and a role assignment cost nothing; Run adds one what-if
   and one deployment per press; while a run is open the job reads the stack once every 15 seconds, and nothing when none is.

## Troubleshooting

**People see "Need admin approval" at their first sign-in (AADSTS90094).** Nobody has granted consent for this registration yet. Assignment is required, so people cannot consent for themselves ([consent errors](https://learn.microsoft.com/entra/identity/enterprise-apps/application-sign-in-unexpected-user-consent-error)). A Cloud Application Administrator grants it once: step 2, "Grant consent for sign-in". If API permissions shows no `openid` or `profile`, run the script first: it declares them.

**The script stops with "already has redirect URIs of another environment".** The registration holds `localhost` redirect URIs and the run asked for a hosted URL, or the other way round, often because `-RedirectBaseUrl` was left out on an App Service's registration. Give that registration's own URL, or use the registration of the other environment (step 2).

**The script stops with "No app registration has client ID".** `-ClientId` names no registration in the tenant of `-TenantId`. It takes the Application (client) ID from App registrations, Overview, not the Object ID there nor the service principal's. Leave `-ClientId` out to find the registration by its name, or create it.

**The script stops with "has no DevopsApp tag".** A registration with that name exists, but the script did not create it, or created it before it tagged its registrations. If it is DevopsApp's registration for this environment, run the script once with the `-ClientId` it prints; it adds the tag. If it is not, pick another `-DisplayName`.

**The script stops with "Conflict: Role '...' (id ...) differs in the registration".** Someone changed a DevopsApp role's value, member types or enabled state, probably in App roles. The app reads role values, so a changed value locks out everyone who holds the role. Run the script with `-ApplyRoleChanges` to set the role back, or change it back by hand.

**The script notes "The front-channel logout URL is ..., not ...".** Someone set another logout URL, and the script leaves it. If sign-out from another app should also sign people out here, set it to `<base URL>/signout-oidc` in App registrations, the registration, Authentication.

**The script stops with "Role '...' exists with another id".** The registration already has a role with that value under another id, usually because it was made by hand. The script will not move it: deleting a role drops its assignments. Either keep the old registration and its ids and manage it by hand (the app reads role values, not ids), or note who holds the role, disable and delete the old role in App roles, run the script, and assign the people again.

**The script stops with "Conflict: Role '...' (id ...) looks like DevopsApp's role '...'".** The registration has a role, under another id, whose value differs from a DevopsApp role's only by an invisible character, as `Admin\u{00AD}` does from `Admin`. Adding DevopsApp's role beside it would leave two roles that look the same in App roles, and people assigned to the wrong one would lose access. Note who holds that role (deleting a role drops its assignments), rename or delete it in App roles, and run the script again.

**The script stops with "A registration looks like '...' but differs by an invisible character".** A registration's display name matches `-DisplayName` only when invisible characters are ignored. The script neither takes it for this environment's registration nor creates a second one beside it. The message shows the name with each such character as `\u{XXXX}`, and the registration's client ID. Rename the registration in App registrations, or, if it is DevopsApp's registration for this environment, run the script with that `-ClientId`.

**Two values that look the same differ by an invisible character.** The script compares names, tags, role values, display names, descriptions, member types, permission types, redirect URIs and the logout URL character by character. Case is ignored only for the registration's display name, its sign-in audience and the service principal's tag. A value edited by hand with an invisible character, such as a soft hyphen, a zero-width space or a byte order mark, is a different value: the script reports it as a change, a note or a conflict. Its messages show every character of a value read from Entra that is outside printable ASCII as `\u{XXXX}`, its code point: `Admin\u{00AD}` is `Admin` followed by a soft hyphen. Correct the value by hand, or let the script set it back (`-ApplyRoleChanges` for a role's value or member types). The script refuses a `-RedirectBaseUrl` or `-LogoutUrl` that holds a control or format character.

**The script stops with "app registrations are named ...".** Display names are not unique in Entra. Run it with `-ClientId <client-id>` of the one you mean.

**The script stops with "Azure CLI is signed in to another tenant".** Run `az login --tenant <tenant-id>` with the tenant you passed in `-TenantId`.

**Someone has the role in Entra but every write is refused.** Their role comes through a group, or `EntraCheck:ServicePrincipalId` names another app's service principal. Assign the role to the person directly (step 5), and compare the ID with the one the script prints.

## Review history

- 2026-12-07, general documentation review: the role table in step 2 said Approver, BackupApprover and Requester only read the inventory and Admin may do everything. It now lists each role's actions from `AuthorizationTable` and `VisibilityTable`, including the Admin's missing preview (DOP-143).
- 2026-12-07, DOP-143: Admin may now preview, and so submit, its own requests; the `Admin` row says so.
