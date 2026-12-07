# Platform deploy checklist

Date: 2026-12-05 · Status: to run before the first deploy of the Web host to App Service, and again whenever its app settings change. Started by DOP-47.

Most checks need only a setting's **name**: in the portal (App Service, Environment variables, the Name column). Only the non-secret settings this table names may be read by value: `AzureAd__Instance`, `AzureAd__TenantId`, `AzureAd__ClientId`, `ASPNETCORE_ENVIRONMENT` and `DOTNET_ENVIRONMENT`. Never print or copy any other value; app settings can hold secrets (CLAUDE.md "Azure and secrets").

## Sign-in (Entra ID)

The Web host refuses to start with a sign-in setting that points anywhere but Microsoft Entra ID (outside `Development`) or widens the token checks (in every environment): `EntraSignInOptionsValidator`, `OpenIdConnectOptionsValidator`. These checks make sure App Service does not depend on that refusal alone, and does not carry a setting that would make the first start fail. The committed `appsettings.json` has no `AzureAd` section, so App Service has to supply it.

| Check | Why |
| --- | --- |
| `AzureAd__Instance` is present and exactly `https://login.microsoftonline.com/` | The host refuses to start without it, and refuses any other instance (another cloud, a proxy, a local provider) |
| `AzureAd__TenantId` is present and is the tenant GUID, never `common`, `organizations` or `consumers` | Those would admit accounts from other tenants; the host refuses them |
| `AzureAd__ClientId` is present and is the app registration's GUID | The host refuses to start without it; it is also the only accepted token audience |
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
