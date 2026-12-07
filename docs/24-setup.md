# Setting up DevopsApp in a new tenant

Date: 2026-12-07 · Status: the steps to run DevopsApp on a developer machine against a new Entra tenant and Azure subscription. Started by DOP-84.

This guide takes you from an empty tenant to the app running on your machine, signed in as its first Admin. Hosting in Azure App Service is in [22-platform-deploy-checklist.md](22-platform-deploy-checklist.md); this guide links to it where the two meet.

Every value below in angle brackets is a placeholder: `<tenant-id>`, `<client-id>`, `<service-principal-id>`, `<subscription-id>`, `<resource-group>`, `<sql-server>`. None of them is a secret. Nothing in this setup creates or needs a client secret.

## 1. Prerequisites

| You need | Why |
| --- | --- |
| Windows with PowerShell 7 | The setup script and the commands below are PowerShell 7; the sign-in certificate lives in the Windows certificate store |
| .NET SDK 10.0.402 exactly | `global.json` pins it and allows no roll-forward |
| Azure CLI, signed in with `az login --tenant <tenant-id>` | The setup script reads and writes the registration through it, and the app calls Azure as you through it |
| An Entra account that can create app registrations and assign app roles: Application Administrator or Cloud Application Administrator | Steps 2 and 5 |
| Privileged Role Administrator or Global Administrator, only for step 4's admin consent | Consent to Microsoft Graph application permissions needs one of them ([grant admin consent](https://learn.microsoft.com/entra/identity/enterprise-apps/grant-admin-consent)) |
| SQL Server 2022 (Express is enough) with Windows authentication | The app's database |
| Reader on each Azure resource group the inventory should scan | Step 8 |
| The repository cloned; run every command from its root | Paths below are relative to it |

## 2. Create the app registration and its roles

The script `tools/setup/Set-AppRegistration.ps1` creates or updates the registration `DevopsApp-local` in your tenant:

- the five app roles, from `tools/setup/app-roles.json`, with fixed ids;
- the web redirect URIs (step 3);
- the service principal (the "enterprise application"), which holds the role assignments.

It changes only what differs and prints what it did. A second run prints `No changes.` It never creates, reads or prints a client secret or a certificate. Roles and redirect URIs it does not manage are left as they are and listed as notes.

First see what it would do. `-WhatIf` only reads:

```powershell
./tools/setup/Set-AppRegistration.ps1 -TenantId <tenant-id> -WhatIf
```

Then run it for real:

```powershell
./tools/setup/Set-AppRegistration.ps1 -TenantId <tenant-id>
```

It ends with the values step 8 needs:

```text
Configuration values (identifiers, not secrets):
  AzureAd:TenantId               <tenant-id>
  AzureAd:ClientId               <client-id>
  EntraCheck:ServicePrincipalId  <service-principal-id>
  Azure:TenantId                 <tenant-id>
```

The roles are these. The app compares the **value** of each, case-sensitively, with the `roles` claim of the sign-in token (`AppRoles` in the code). The ids are the same in every tenant.

| Value | Display name | Id | Allows today |
| --- | --- | --- | --- |
| `Admin` | Administrators | `8b8590fa-3241-4545-a45f-aa617291d8db` | Everything: Projects, scanning the inventory, approving removals |
| `Approver` | Approvers | `35470d90-76c5-42b4-b765-4fb4d22f5044` | Reading the inventory |
| `BackupApprover` | Backup approvers | `58ee4846-daeb-4656-aac5-a07350c342ec` | Reading the inventory |
| `Requester` | Requesters | `50950409-54b6-42b4-9f8f-bc608e6ff088` | Reading the inventory |
| `Viewer` | Viewers | `7d2afccf-8f9c-48ee-bace-60e80230c8af` | Reading the inventory |

An account with none of these roles can sign in but sees only "Access denied".

Options:

| Parameter | Use it when |
| --- | --- |
| `-DisplayName <name>` | You want another name than `DevopsApp-local` |
| `-ClientId <client-id>` | Several registrations share the display name; the script stops and asks for this |
| `-RedirectBaseUrl <url>, <url>` | The app also runs somewhere other than `https://localhost` (step 3) |
| `-LogoutUrl <url>` | The front-channel logout URL should not be `<first base URL>/signout-oidc` |

**Check.** Run the `-WhatIf` command again: it ends with `No changes.` In the [Entra admin center](https://entra.microsoft.com), App registrations, `DevopsApp-local`, App roles lists the five roles.

## 3. Redirect URIs

Entra sends people back to the app only at a registered redirect URI. For each base URL in `-RedirectBaseUrl` the script registers two, on the Web platform:

| Redirect URI | Used for |
| --- | --- |
| `<base URL>/signin-oidc` | Returning from sign-in |
| `<base URL>/signout-callback-oidc` | Returning from sign-out |

It also sets the front-channel logout URL to `<first base URL>/signout-oidc` and turns off the implicit grant: the app signs in with the authorization code flow.

| Where the app runs | `-RedirectBaseUrl` |
| --- | --- |
| Locally only | `https://localhost` (the default) |
| Locally and in App Service | `https://localhost, https://<app-name>.azurewebsites.net` |

`https://localhost` covers every local port: Entra ignores the port of a `localhost` redirect URI ([redirect URI restrictions](https://learn.microsoft.com/entra/identity-platform/reply-url#localhost-exceptions)). For App Service, [docs/22](22-platform-deploy-checklist.md) lists the sign-in settings the host must carry there.

**Check.** App registrations, `DevopsApp-local`, Authentication: the Web platform lists the URIs, and both implicit grant boxes are cleared.

## 4. Microsoft Graph permissions

The app calls Microsoft Graph before every write action, to check that the person's account still exists, is enabled and holds the role (the Entra ID account check). It also calls Graph to search people in Add member on Projects. It calls Graph **as its Azure identity** (`Azure:Credential`, step 8), never as the app registration, so the permissions belong to that identity. The registration `DevopsApp-local` needs no API permission: sign-in asks only for `openid` and `profile`.

| `Azure:Credential` | Who calls Graph | What to grant |
| --- | --- | --- |
| `AzureCli` (local development, this guide) | You, through Azure CLI | Nothing. A member account reads users and app role assignments by default; a guest account cannot |
| `CertificateFromUserStore` (local tests with a test service principal) | The test service principal | `User.Read.All` and `Application.Read.All`, application permissions, with admin consent (below) |
| `ManagedIdentity` (App Service) | The user-assigned managed identity | The same two; see [docs/22](22-platform-deploy-checklist.md), "Entra ID check before write actions" |

`User.Read.All` covers the people search as well ([list users](https://learn.microsoft.com/graph/api/user-list)). `Application.Read.All` lets the check read the app's roles and their assignments.

To grant them to a test service principal: in the Entra admin center, App registrations, open **the test service principal's registration** (not `DevopsApp-local`), API permissions, Add a permission, Microsoft Graph, Application permissions. Select `User.Read.All` and `Application.Read.All`, add them, then select **Grant admin consent for** your tenant.

**Check.** The Status column shows "Granted for" your tenant on both rows.

## 5. Assign the first Admin

Roles are assigned on the service principal, to each person **directly**. The account check sees only direct assignments: someone whose role comes through a group is refused and signed out at their first write.

In the Entra admin center:

1. Open Enterprise applications. The list starts filtered to "Application type == Enterprise Applications", which hides any app without the integrated-app tag, as a registration created outside the portal may be. **Clear the filters**, then search for `DevopsApp-local` by name.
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

The app redeems the sign-in code with a client credential. Locally that credential is a certificate whose private key stays in your Windows certificate store; `appsettings.Development.json` already names it by subject, `CN=DevopsApp-local-dev`, in `CurrentUser/My`. You create it once per machine and upload only its public part:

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
| `Azure:Credential` | How the app calls Azure and Graph: `AzureCli` locally. It defaults to `None`, and then every inventory scan fails at once, in a few milliseconds | Yes |
| `Azure:TenantId` | The tenant Azure CLI signs in to; it must equal `AzureAd:TenantId` while `EntraCheck:ServicePrincipalId` is set | With `Azure:Credential` |
| `EntraCheck:ServicePrincipalId` | The service principal's object ID, from step 2. Unset, the account check before write actions is off and the app logs that at start | Locally no; outside `Development` yes |
| `Inventory:ResourceGroups:<n>:SubscriptionId`, `Inventory:ResourceGroups:<n>:ResourceGroup` | Extra resource groups to scan, `<n>` counting from 0 | No |
| `Inventory:ScanOnStart` | `false` stops the scan the app runs at start; the default is `true` | No |

**What the inventory scans.** Once DOP-86 is merged, the inventory scans the resource group of every project environment, plus each group in `Inventory:ResourceGroups`; an Admin adds environments on the Projects page. Until DOP-86 is merged, it scans only `Inventory:ResourceGroups`. Either way, your Azure CLI account needs Reader on each group.

```powershell
$env:Inventory__ResourceGroups__0__SubscriptionId = '<subscription-id>'
$env:Inventory__ResourceGroups__0__ResourceGroup = '<resource-group>'
```

**Check.** The app starts (step 9). A missing or malformed key stops it at start with a message naming the key.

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
| "Access denied" after sign-in | The account has no app role: step 5, then sign out and in again |
| An Entra error page saying the application was not found in the directory (AADSTS700016) | `AzureAd:TenantId` or `AzureAd:ClientId` still hold the original tenant's values from `appsettings.Development.json`: step 8, in this session |
| An Entra error page about the redirect URI (AADSTS50011) | The URL you opened is not registered: step 3 |
| The app's "Sign-in failed" page, after you signed in at Microsoft | The app could not finish the sign-in; its console log line "Sign-in failed with ..." names the reason. Check the certificate first: step 6 |
| Inventory, Scan now: the scan completes | Azure CLI and Reader on the groups work |
| Inventory: every scan fails within a few milliseconds | `Azure:Credential` is unset: step 8 |
| Projects, Add member: "Directory search is unavailable" | Graph refused the search: step 4 |

## Troubleshooting

**The script stops with "Role '...' exists with another id".** The registration already has a role with that value under another id, usually because it was made by hand. The script will not move it: deleting a role drops its assignments. Either keep the old registration and its ids and manage it by hand (the app reads role values, not ids), or note who holds the role, disable and delete the old role in App roles, run the script, and assign the people again.

**The script stops with "app registrations are named ...".** Display names are not unique in Entra. Run it with `-ClientId <client-id>` of the one you mean.

**The script stops with "Azure CLI is signed in to another tenant".** Run `az login --tenant <tenant-id>` with the tenant you passed in `-TenantId`.

**Someone has the role in Entra but every write is refused.** Their role comes through a group, or `EntraCheck:ServicePrincipalId` names another app's service principal. Assign the role to the person directly (step 5), and compare the ID with the one the script prints.
