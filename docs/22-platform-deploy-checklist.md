# Platform deploy checklist

Date: 2026-12-05 · Status: to run before the first deploy of the Web host to App Service, and again whenever its app settings change. Started by DOP-47.

Check setting **names** only: in the portal (App Service, Environment variables, the Name column) or with a query that returns names alone. Never print or copy values; app settings can hold secrets (CLAUDE.md "Azure and secrets").

## Sign-in (Entra ID)

The Web host refuses to start with a sign-in setting that points anywhere but Microsoft Entra ID (outside `Development`) or widens the token checks (in every environment): `EntraSignInOptionsValidator`, `OpenIdConnectOptionsValidator`. These checks make sure App Service does not depend on that refusal alone, and does not carry a setting that would make the first start fail.

| Check | Why |
| --- | --- |
| No `AzureAd__Authority` app setting, on the app or on any slot | `Authority` exists only for the local provider in `tools/LocalOidc`; outside `Development` the host refuses it. Sign-in uses `Instance` and `TenantId` |
| `AzureAd__Instance` absent or exactly `https://login.microsoftonline.com/` | Any other instance (another cloud, a proxy, a local provider) sends the sign-in to a host nobody has proven; the host refuses it |
| `AzureAd__TenantId` is the tenant GUID, never `common`, `organizations` or `consumers` | Those would admit accounts from other tenants |
| No `AzureAd__MetadataAddress` and no `AzureAd__TokenValidationParameters__*` app setting | They reach the OpenID Connect handler directly: the discovery document, the clock skew, the accepted audiences and issuers |
| `ASPNETCORE_ENVIRONMENT` and `DOTNET_ENVIRONMENT` absent or `Production`; never `Development` or `Testing` | `Development` accepts a local `Authority` on `https://localhost`; `Testing` is the environment of the test sign-in handler |
