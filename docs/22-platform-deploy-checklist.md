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
