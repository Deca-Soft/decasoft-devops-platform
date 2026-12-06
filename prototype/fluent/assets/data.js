/*
  Decasoft Agentic DevOps Platform prototype: sample data.

  One JSON-shaped object, shaped like the DTOs the backend would return.
  app.js deep-copies it into session state on first load and on "Reset demo".
  Strings may contain {{param}} placeholders; app.js fills them from a request version's params.

  Top-level collections:
    meta, users, roles, subscriptions, resourceGroups, projects, environments, resources,
    pricing, budgets, policies, requests, accessRequests, events,
    blueprints (proposal templates the scripted assistant instantiates),
    assistantFlows (scripted chat for New request), reviewerQa (scripted "Ask the reviewer"),
    goldenPath (New project standard stack)
*/
window.DEVOPS_SEED = {
  "meta": {
    "now": "2026-12-04T10:00:00Z",
    "tenant": "contoso.example",
    "devopsOrg": "dev.azure.com/contoso",
    "seq": { "request": 1050, "access": 209, "event": 100, "breakGlass": 18 }
  },

  "users": [
    { "id": "u-mrios", "name": "Martina Ríos", "initials": "MR", "upn": "m.rios", "title": "Tech lead · Billing, Customers, Logistics" },
    { "id": "u-srojo", "name": "Sebastián Rojo", "initials": "SR", "upn": "s.rojo", "title": "DevOps engineer · approver" },
    { "id": "u-lgomez", "name": "Lucía Gómez", "initials": "LG", "upn": "l.gomez", "title": "Platform engineer · backup approver" },
    { "id": "u-nvega", "name": "Nicolás Vega", "initials": "NV", "upn": "n.vega", "title": "Tech lead · production approver" },
    { "id": "u-dperez", "name": "Diego Pérez", "initials": "DP", "upn": "d.perez", "title": "Developer · Reporting (on call)" },
    { "id": "u-acosta", "name": "Ana Costa", "initials": "AC", "upn": "a.costa", "title": "Project lead · Collections, Treasury" },
    { "id": "u-platform", "name": "Decasoft Agentic DevOps Platform", "initials": "DS", "upn": "svc-devops-platform", "title": "Platform identity", "system": true },
    { "id": "u-assistant", "name": "Assistant agent", "initials": "AI", "upn": "assistant-agent", "title": "Read-only in Azure", "system": true },
    { "id": "u-reviewer", "name": "Reviewer agent", "initials": "RV", "upn": "reviewer-agent", "title": "Explains risks, never approves", "system": true }
  ],

  "roles": [
    { "key": "requester", "label": "Requester", "userId": "u-mrios" },
    { "key": "approver", "label": "Approver", "userId": "u-srojo" },
    { "key": "backup", "label": "Backup approver", "userId": "u-lgomez" },
    { "key": "prodapprover", "label": "Prod approver", "userId": "u-nvega" },
    { "key": "admin", "label": "Admin", "userId": "u-srojo" }
  ],

  "admins": [ "u-srojo" ],

  "settings": [
    {"key":"prodPool","name":"Production approver pool","value":"Sebastián Rojo, Lucía Gómez, Nicolás Vega","help":"Production needs two approvers who are not the requester."},
    {"key":"ownVersion","name":"Block approving your own version","value":"Off for DevOps approvers and Admin","help":"When off, the requester receives a report of what was asked and what was approved.","options":["Off for DevOps approvers and Admin","On"]},
    {"key":"templateGuard","name":"Template guard allow-list","value":"Only what the golden path needs; deploymentScripts denied","help":"Resource types and roles each blueprint may contain."},
    {"key":"denySettings","name":"Stack deny settings","value":"none","help":"Whether Azure blocks changes made outside the deployment stack.","options":["none","denyDelete","denyWriteAndDelete"]},
    {"key":"breakGlass","name":"Emergency (break-glass) elevation","value":"On","help":"Does not remove the tenant's emergency accounts.","options":["On","Off"]},
    {"key":"breakGlassRole","name":"Break-glass role","value":"Contributor, never Owner","help":"Role, eligible people and maximum duration."},
    {"key":"appSettings","name":"App settings read mode","value":"Redacting reader","help":"What the platform may read from app settings. Redacting reader: a separate component hides secret values and passes on names, Key Vault reference status and allow-listed ordinary values.","options":["Names only","Redacting reader"]},
    {"key":"auditRetention","name":"Audit retention","value":"To be set","help":"How long the audit history is kept."},
    {"key":"costThreshold","name":"Cost increase that needs an extra approval","value":"To be set","help":"Amount or percentage per month."},
    {"key":"devExemptions","name":"Dev exemptions from private endpoints","value":"None","help":"Each exemption has an expiry date."},
    {"key":"accessApproval","name":"Where access requests are approved","value":"PIM if licensed","help":"PIM needs licensing.","options":["PIM if licensed","In the platform"]},
    {"key":"noiseSecond","name":"New noise rule affecting production needs a second approver","value":"On","help":"Noise rules hide changes in later previews.","options":["On","Off"]}
  ],

  "settingsLog": [],

  "subscriptions": [
    { "id": "sub-nonprod", "name": "sub-contoso-nonprod", "shortId": "8f3c…a1d2" },
    { "id": "sub-prod", "name": "sub-contoso-prod", "shortId": "2b71…c90e" }
  ],

  "resourceGroups": [
    { "name": "rg-shared-tools", "subscriptionId": "sub-nonprod", "environmentId": null, "note": "Not linked to a project" }
  ],

  "projects": [
    { "id": "billing", "name": "Billing", "code": "billing", "ownerId": "u-mrios", "costCenter": "CC-210 Finance", "status": "Active", "devopsProject": "Billing", "budgetId": "bud-billing" },
    { "id": "customers", "name": "Customers", "code": "customers", "ownerId": "u-mrios", "costCenter": "CC-120 Sales", "status": "Active", "devopsProject": "Customers", "budgetId": "bud-customers" },
    { "id": "logistics", "name": "Logistics", "code": "logistics", "ownerId": "u-mrios", "costCenter": "CC-330 Operations", "status": "Active", "devopsProject": "Logistics", "budgetId": "bud-logistics" },
    { "id": "reporting", "name": "Reporting", "code": "reporting", "ownerId": "u-dperez", "costCenter": "CC-410 Data", "status": "Active", "devopsProject": "Reporting", "budgetId": "bud-reporting" },
    { "id": "collections", "name": "Collections", "code": "collections", "ownerId": "u-acosta", "costCenter": "CC-210 Finance", "status": "Active", "devopsProject": "Collections", "budgetId": "bud-collections" },
    { "id": "treasury", "name": "Treasury", "code": "treasury", "ownerId": "u-acosta", "costCenter": "CC-210 Finance", "status": "Proposed", "devopsProject": "Treasury", "budgetId": "bud-treasury" }
  ],

  "environments": [
    { "id": "billing-dev", "projectId": "billing", "name": "dev", "subscriptionId": "sub-nonprod", "resourceGroup": "rg-billing-dev", "region": "East US 2", "isProduction": false, "expiresAt": "2027-12-31", "ownerId": "u-mrios", "locks": [] },
    { "id": "billing-test", "projectId": "billing", "name": "test", "subscriptionId": "sub-nonprod", "resourceGroup": "rg-billing-test", "region": "East US 2", "isProduction": false, "expiresAt": "2027-06-30", "ownerId": "u-mrios", "locks": [] },
    { "id": "billing-prod", "projectId": "billing", "name": "prod", "subscriptionId": "sub-prod", "resourceGroup": "rg-billing-prod", "region": "East US 2", "isProduction": true, "expiresAt": null, "ownerId": "u-mrios", "locks": [ { "name": "lock-rg-billing-prod", "level": "CanNotDelete", "scope": "rg-billing-prod" } ] },
    { "id": "customers-dev", "projectId": "customers", "name": "dev", "subscriptionId": "sub-nonprod", "resourceGroup": "rg-customers-dev", "region": "East US 2", "isProduction": false, "expiresAt": "2027-12-31", "ownerId": "u-mrios", "locks": [] },
    { "id": "customers-test", "projectId": "customers", "name": "test", "subscriptionId": "sub-nonprod", "resourceGroup": "rg-customers-test", "region": "East US 2", "isProduction": false, "expiresAt": "2026-12-11", "ownerId": "u-mrios", "locks": [] },
    { "id": "customers-prod", "projectId": "customers", "name": "prod", "subscriptionId": "sub-prod", "resourceGroup": "rg-customers-prod", "region": "East US 2", "isProduction": true, "expiresAt": null, "ownerId": "u-mrios", "locks": [ { "name": "lock-rg-customers-prod", "level": "CanNotDelete", "scope": "rg-customers-prod" }, { "name": "lock-sqldb-customers", "level": "CanNotDelete", "scope": "sqldb-customers" } ] },
    { "id": "logistics-dev", "projectId": "logistics", "name": "dev", "subscriptionId": "sub-nonprod", "resourceGroup": "rg-logistics-dev", "region": "Central US", "isProduction": false, "expiresAt": "2027-12-31", "ownerId": "u-mrios", "locks": [] },
    { "id": "logistics-test", "projectId": "logistics", "name": "test", "subscriptionId": "sub-nonprod", "resourceGroup": "rg-logistics-test", "region": "Central US", "isProduction": false, "expiresAt": "2027-03-31", "ownerId": "u-mrios", "locks": [] },
    { "id": "reporting-dev", "projectId": "reporting", "name": "dev", "subscriptionId": "sub-nonprod", "resourceGroup": "rg-reporting-dev", "region": "East US 2", "isProduction": false, "expiresAt": "2026-12-09", "ownerId": "u-dperez", "locks": [] },
    { "id": "collections-test", "projectId": "collections", "name": "test", "subscriptionId": "sub-nonprod", "resourceGroup": "rg-collections-test", "region": "East US 2", "isProduction": false, "expiresAt": "2027-04-30", "ownerId": "u-acosta", "locks": [] },
    { "id": "collections-prod", "projectId": "collections", "name": "prod", "subscriptionId": "sub-prod", "resourceGroup": "rg-collections-prod", "region": "East US 2", "isProduction": true, "expiresAt": null, "ownerId": "u-acosta", "locks": [ { "name": "lock-rg-collections-prod", "level": "CanNotDelete", "scope": "rg-collections-prod" } ] }
  ],

  "resources": [
    { "id": "billing-dev/asp", "environmentId": "billing-dev", "resourceGroup": "rg-billing-dev", "logicalKey": "asp", "name": "asp-billing-dev", "type": "App Service plan", "sku": "P1v3 × 2", "config": "Linux", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-12-31", "environment": "dev" }, "connections": [] },
    { "id": "billing-dev/app-api", "environmentId": "billing-dev", "resourceGroup": "rg-billing-dev", "logicalKey": "app-api", "name": "app-billing-api-dev", "type": "App Service", "sku": "on asp-billing-dev", "config": "Managed identity · KV references", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-12-31", "environment": "dev" }, "connections": [ { "to": "billing-dev/kv", "kind": "Key Vault references (managed identity)" }, { "to": "billing-dev/sqldb", "kind": "Azure SQL · Entra auth (managed identity)" }, { "to": "billing-dev/st", "kind": "Blob storage (managed identity)" }, { "to": "billing-dev/appi", "kind": "Telemetry" } ], "settings": { "Features__NewInvoiceEngine": "true", "Pdf__Endpoint": "https://app-billing-pdf-dev.azurewebsites.net" } },
    { "id": "billing-dev/app-web", "environmentId": "billing-dev", "resourceGroup": "rg-billing-dev", "logicalKey": "app-web", "name": "app-billing-web-dev", "type": "App Service", "sku": "on asp-billing-dev", "config": "Managed identity", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-12-31", "environment": "dev" }, "connections": [ { "to": "billing-dev/app-api", "kind": "HTTPS (private)" }, { "to": "billing-dev/appi", "kind": "Telemetry" } ] },
    { "id": "billing-dev/app-notif", "environmentId": "billing-dev", "resourceGroup": "rg-billing-dev", "logicalKey": "app-notif", "name": "app-billing-notif-dev", "type": "App Service", "sku": "on asp-billing-dev", "config": "Managed identity · KV references", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-12-31", "environment": "dev" }, "connections": [ { "to": "billing-dev/kv", "kind": "Key Vault references (managed identity)" }, { "to": "billing-dev/appi", "kind": "Telemetry" } ] },
    { "id": "billing-dev/app-pdf", "environmentId": "billing-dev", "resourceGroup": "rg-billing-dev", "logicalKey": "app-pdf", "name": "app-billing-pdf-dev", "type": "App Service", "sku": "on asp-billing-dev", "config": "Managed identity · KV references", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-12-31", "environment": "dev" }, "connections": [ { "to": "billing-dev/st", "kind": "Blob storage (managed identity)" }, { "to": "billing-dev/kv", "kind": "Key Vault references (managed identity)" }, { "to": "billing-dev/appi", "kind": "Telemetry" } ] },
    { "id": "billing-dev/func-close", "environmentId": "billing-dev", "resourceGroup": "rg-billing-dev", "logicalKey": "func-close", "name": "func-billing-close-dev", "type": "Function App", "sku": "Premium EP1", "config": "Timer · nightly close", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-12-31", "environment": "dev" }, "connections": [ { "to": "billing-dev/sqldb", "kind": "Azure SQL · Entra auth (managed identity)" }, { "to": "billing-dev/kv", "kind": "Key Vault references (managed identity)" }, { "to": "billing-dev/appi", "kind": "Telemetry" } ] },
    { "id": "billing-dev/sqldb", "environmentId": "billing-dev", "resourceGroup": "rg-billing-dev", "logicalKey": "sqldb", "name": "sql-billing-dev/sqldb-billing", "type": "Azure SQL database", "sku": "S2", "config": "Entra-only auth · private endpoint", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-12-31", "environment": "dev" }, "connections": [] },
    { "id": "billing-dev/kv", "environmentId": "billing-dev", "resourceGroup": "rg-billing-dev", "logicalKey": "kv", "name": "kv-billing-dev", "type": "Key Vault", "sku": "Standard", "config": "RBAC · private endpoint", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-12-31", "environment": "dev" }, "connections": [] },
    { "id": "billing-dev/st", "environmentId": "billing-dev", "resourceGroup": "rg-billing-dev", "logicalKey": "st", "name": "stbillingdev", "type": "Storage account", "sku": "Standard_LRS", "config": "Public blob access: on", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-12-31", "environment": "dev" }, "connections": [] },
    { "id": "billing-dev/appi", "environmentId": "billing-dev", "resourceGroup": "rg-billing-dev", "logicalKey": "appi", "name": "appi-billing-dev", "type": "Application Insights", "sku": "Workspace-based", "config": "log-billing-dev", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-12-31", "environment": "dev" }, "connections": [] },

    { "id": "billing-test/asp", "environmentId": "billing-test", "resourceGroup": "rg-billing-test", "logicalKey": "asp", "name": "asp-billing-test", "type": "App Service plan", "sku": "B2 × 2", "config": "Linux", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-06-30", "environment": "test" }, "connections": [] },
    { "id": "billing-test/app-api", "environmentId": "billing-test", "resourceGroup": "rg-billing-test", "logicalKey": "app-api", "name": "app-billing-api-test", "type": "App Service", "sku": "on asp-billing-test", "config": "Managed identity · KV references", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-06-30", "environment": "test" }, "connections": [ { "to": "billing-test/kv", "kind": "Key Vault references (managed identity)" }, { "to": "billing-test/sqldb", "kind": "Azure SQL · Entra auth (managed identity)" }, { "to": "billing-test/appi", "kind": "Telemetry" } ] },
    { "id": "billing-test/app-web", "environmentId": "billing-test", "resourceGroup": "rg-billing-test", "logicalKey": "app-web", "name": "app-billing-web-test", "type": "App Service", "sku": "on asp-billing-test", "config": "Managed identity", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-06-30", "environment": "test" }, "connections": [ { "to": "billing-test/app-api", "kind": "HTTPS (private)" }, { "to": "billing-test/appi", "kind": "Telemetry" } ] },
    { "id": "billing-test/sqldb", "environmentId": "billing-test", "resourceGroup": "rg-billing-test", "logicalKey": "sqldb", "name": "sql-billing-test/sqldb-billing", "type": "Azure SQL database", "sku": "S0", "config": "Entra-only auth · private endpoint", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-06-30", "environment": "test" }, "connections": [] },
    { "id": "billing-test/kv", "environmentId": "billing-test", "resourceGroup": "rg-billing-test", "logicalKey": "kv", "name": "kv-billing-test", "type": "Key Vault", "sku": "Standard", "config": "RBAC · private endpoint", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-06-30", "environment": "test" }, "connections": [] },
    { "id": "billing-test/st", "environmentId": "billing-test", "resourceGroup": "rg-billing-test", "logicalKey": "st", "name": "stbillingtest", "type": "Storage account", "sku": "Standard_LRS", "config": "Public blob access: off", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-06-30", "environment": "test" }, "connections": [] },
    { "id": "billing-test/appi", "environmentId": "billing-test", "resourceGroup": "rg-billing-test", "logicalKey": "appi", "name": "appi-billing-test", "type": "Application Insights", "sku": "Workspace-based", "config": "log-billing-test", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-210", "expires": "2027-06-30", "environment": "test" }, "connections": [] },

    { "id": "billing-prod/asp", "environmentId": "billing-prod", "resourceGroup": "rg-billing-prod", "logicalKey": "asp", "name": "asp-billing-prod", "type": "App Service plan", "sku": "P1v3 × 3", "config": "Linux · zone redundant", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-210", "environment": "prod" }, "connections": [] },
    { "id": "billing-prod/app-api", "environmentId": "billing-prod", "resourceGroup": "rg-billing-prod", "logicalKey": "app-api", "name": "app-billing-api-prod", "type": "App Service", "sku": "on asp-billing-prod", "config": "Managed identity · KV references", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-210", "environment": "prod" }, "connections": [ { "to": "billing-prod/kv", "kind": "Key Vault references (managed identity)" }, { "to": "billing-prod/sqldb", "kind": "Azure SQL · Entra auth (managed identity)" }, { "to": "billing-prod/st", "kind": "Blob storage (managed identity)" }, { "to": "billing-prod/appi", "kind": "Telemetry" } ], "settings": { "Features__NewInvoiceEngine": "true", "Pdf__Endpoint": "https://app-billing-pdf-prod.azurewebsites.net" },
      "drift": { "status": "Open", "detectedAt": "2026-12-03T06:00:00Z", "detectedBy": "settings snapshot compare · who: Activity log", "changedBy": "u-dperez", "changedAt": "2026-12-02T22:14:00Z", "via": "Azure portal during break-glass BG-17", "breakGlassId": "BG-17", "eventIds": [ "ev-008", "ev-009", "ev-010" ], "template": "billing-prod.bicep (v14)",
        "changes": [ { "property": "App setting Features__NewInvoiceEngine", "templateValue": "false", "actualValue": "true" } ] } },
    { "id": "billing-prod/app-web", "environmentId": "billing-prod", "resourceGroup": "rg-billing-prod", "logicalKey": "app-web", "name": "app-billing-web-prod", "type": "App Service", "sku": "on asp-billing-prod", "config": "Managed identity", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-210", "environment": "prod" }, "connections": [ { "to": "billing-prod/app-api", "kind": "HTTPS (private)" }, { "to": "billing-prod/appi", "kind": "Telemetry" } ] },
    { "id": "billing-prod/app-notif", "environmentId": "billing-prod", "resourceGroup": "rg-billing-prod", "logicalKey": "app-notif", "name": "app-billing-notif-prod", "type": "App Service", "sku": "on asp-billing-prod", "config": "Managed identity · KV references", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-210", "environment": "prod" }, "connections": [ { "to": "billing-prod/kv", "kind": "Key Vault references (managed identity)" }, { "to": "billing-prod/appi", "kind": "Telemetry" } ] },
    { "id": "billing-prod/app-pdf", "environmentId": "billing-prod", "resourceGroup": "rg-billing-prod", "logicalKey": "app-pdf", "name": "app-billing-pdf-prod", "type": "App Service", "sku": "on asp-billing-prod", "config": "Managed identity · KV references", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-210", "environment": "prod" }, "connections": [ { "to": "billing-prod/st", "kind": "Blob storage (managed identity)" }, { "to": "billing-prod/kv", "kind": "Key Vault references (managed identity)" } ] },
    { "id": "billing-prod/func-close", "environmentId": "billing-prod", "resourceGroup": "rg-billing-prod", "logicalKey": "func-close", "name": "func-billing-close-prod", "type": "Function App", "sku": "Premium EP1", "config": "Timer · nightly close", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-210", "environment": "prod" }, "connections": [ { "to": "billing-prod/sqldb", "kind": "Azure SQL · Entra auth (managed identity)" }, { "to": "billing-prod/kv", "kind": "Key Vault references (managed identity)" } ] },
    { "id": "billing-prod/sqldb", "environmentId": "billing-prod", "resourceGroup": "rg-billing-prod", "logicalKey": "sqldb", "name": "sql-billing-prod/sqldb-billing", "type": "Azure SQL database", "sku": "S3", "config": "Entra-only auth · private endpoint", "managedBy": "platform", "lock": "CanNotDelete", "tags": { "owner": "m.rios", "cost-center": "CC-210", "environment": "prod" }, "connections": [] },
    { "id": "billing-prod/kv", "environmentId": "billing-prod", "resourceGroup": "rg-billing-prod", "logicalKey": "kv", "name": "kv-billing-prod", "type": "Key Vault", "sku": "Premium", "config": "RBAC · purge protection · private endpoint", "managedBy": "platform", "lock": "CanNotDelete", "tags": { "owner": "m.rios", "cost-center": "CC-210", "environment": "prod" }, "connections": [] },
    { "id": "billing-prod/st", "environmentId": "billing-prod", "resourceGroup": "rg-billing-prod", "logicalKey": "st", "name": "stbillingprod", "type": "Storage account", "sku": "Standard_ZRS", "config": "Public blob access: off", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-210", "environment": "prod" }, "connections": [] },
    { "id": "billing-prod/appi", "environmentId": "billing-prod", "resourceGroup": "rg-billing-prod", "logicalKey": "appi", "name": "appi-billing-prod", "type": "Application Insights", "sku": "Workspace-based", "config": "log-billing-prod", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-210", "environment": "prod" }, "connections": [] },

    { "id": "customers-dev/asp", "environmentId": "customers-dev", "resourceGroup": "rg-customers-dev", "logicalKey": "asp", "name": "asp-customers-dev", "type": "App Service plan", "sku": "B2 × 1", "config": "Linux", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-120", "expires": "2027-12-31", "environment": "dev" }, "connections": [] },
    { "id": "customers-dev/app-api", "environmentId": "customers-dev", "resourceGroup": "rg-customers-dev", "logicalKey": "app-api", "name": "app-customers-api-dev", "type": "App Service", "sku": "on asp-customers-dev", "config": "Managed identity · KV references", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-120", "expires": "2027-12-31", "environment": "dev" }, "connections": [ { "to": "customers-dev/kv", "kind": "Key Vault references (managed identity)" }, { "to": "customers-dev/sqldb", "kind": "Azure SQL · Entra auth (managed identity)" } ] },
    { "id": "customers-dev/app-portal", "environmentId": "customers-dev", "resourceGroup": "rg-customers-dev", "logicalKey": "app-portal", "name": "app-customers-portal-dev", "type": "App Service", "sku": "on asp-customers-dev", "config": "Managed identity", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-120", "expires": "2027-12-31", "environment": "dev" }, "connections": [ { "to": "customers-dev/app-api", "kind": "HTTPS (private)" } ] },
    { "id": "customers-dev/sqldb", "environmentId": "customers-dev", "resourceGroup": "rg-customers-dev", "logicalKey": "sqldb", "name": "sql-customers-dev/sqldb-customers", "type": "Azure SQL database", "sku": "GP_S_Gen5_1", "config": "Collation Latin1_General_100_CI_AS_SC_UTF8", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-120", "expires": "2027-12-31", "environment": "dev" }, "connections": [] },
    { "id": "customers-dev/kv", "environmentId": "customers-dev", "resourceGroup": "rg-customers-dev", "logicalKey": "kv", "name": "kv-customers-dev", "type": "Key Vault", "sku": "Standard", "config": "RBAC", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-120", "expires": "2027-12-31", "environment": "dev" }, "connections": [] },

    { "id": "customers-test/asp", "environmentId": "customers-test", "resourceGroup": "rg-customers-test", "logicalKey": "asp", "name": "asp-customers-test", "type": "App Service plan", "sku": "P2v3 × 3", "config": "Linux", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-120", "expires": "2026-12-11", "environment": "test" }, "connections": [] },
    { "id": "customers-test/app-api", "environmentId": "customers-test", "resourceGroup": "rg-customers-test", "logicalKey": "app-api", "name": "app-customers-api-test", "type": "App Service", "sku": "on asp-customers-test", "config": "Managed identity · KV references", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-120", "expires": "2026-12-11", "environment": "test" }, "connections": [ { "to": "customers-test/kv", "kind": "Key Vault references (managed identity)" }, { "to": "customers-test/sqldb", "kind": "Azure SQL · Entra auth (managed identity)" }, { "to": "customers-test/appi", "kind": "Telemetry" } ] },
    { "id": "customers-test/app-portal", "environmentId": "customers-test", "resourceGroup": "rg-customers-test", "logicalKey": "app-portal", "name": "app-customers-portal-test", "type": "App Service", "sku": "on asp-customers-test", "config": "Managed identity", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-120", "expires": "2026-12-11", "environment": "test" }, "connections": [ { "to": "customers-test/app-api", "kind": "HTTPS (private)" } ] },
    { "id": "customers-test/sqldb", "environmentId": "customers-test", "resourceGroup": "rg-customers-test", "logicalKey": "sqldb", "name": "sql-customers-test/sqldb-customers", "type": "Azure SQL database", "sku": "GP_S_Gen5_2", "config": "Collation Latin1_General_100_CI_AS_SC_UTF8", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-120", "expires": "2026-12-11", "environment": "test" }, "connections": [] },
    { "id": "customers-test/kv", "environmentId": "customers-test", "resourceGroup": "rg-customers-test", "logicalKey": "kv", "name": "kv-customers-test", "type": "Key Vault", "sku": "Standard", "config": "RBAC · private endpoint", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-120", "expires": "2026-12-11", "environment": "test" }, "connections": [] },
    { "id": "customers-test/appi", "environmentId": "customers-test", "resourceGroup": "rg-customers-test", "logicalKey": "appi", "name": "appi-customers-test", "type": "Application Insights", "sku": "Workspace-based", "config": "log-customers-test", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-120", "expires": "2026-12-11", "environment": "test" }, "connections": [] },

    { "id": "customers-prod/asp", "environmentId": "customers-prod", "resourceGroup": "rg-customers-prod", "logicalKey": "asp", "name": "asp-customers-prod", "type": "App Service plan", "sku": "P1v3 × 3", "config": "Linux · zone redundant", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-120", "environment": "prod" }, "connections": [] },
    { "id": "customers-prod/app-api", "environmentId": "customers-prod", "resourceGroup": "rg-customers-prod", "logicalKey": "app-api", "name": "app-customers-api-prod", "type": "App Service", "sku": "on asp-customers-prod", "config": "Managed identity · KV references", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-120", "environment": "prod" }, "connections": [ { "to": "customers-prod/kv", "kind": "Key Vault references (managed identity)" }, { "to": "customers-prod/sqldb", "kind": "Azure SQL · Entra auth (managed identity)" }, { "to": "customers-prod/appi", "kind": "Telemetry" } ] },
    { "id": "customers-prod/app-portal", "environmentId": "customers-prod", "resourceGroup": "rg-customers-prod", "logicalKey": "app-portal", "name": "app-customers-portal-prod", "type": "App Service", "sku": "on asp-customers-prod", "config": "Managed identity", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-120", "environment": "prod" }, "connections": [ { "to": "customers-prod/app-api", "kind": "HTTPS (private)" } ] },
    { "id": "customers-prod/sqldb", "environmentId": "customers-prod", "resourceGroup": "rg-customers-prod", "logicalKey": "sqldb", "name": "sql-customers-prod/sqldb-customers", "type": "Azure SQL database", "sku": "GP_S_Gen5_2", "config": "Collation SQL_Latin1_General_CP1_CI_AS · firewall rule AllowOfficeVPN", "managedBy": "platform", "lock": "CanNotDelete", "tags": { "owner": "m.rios", "cost-center": "CC-120", "environment": "prod" }, "connections": [] },
    { "id": "customers-prod/kv", "environmentId": "customers-prod", "resourceGroup": "rg-customers-prod", "logicalKey": "kv", "name": "kv-customers-prod", "type": "Key Vault", "sku": "Premium", "config": "RBAC · purge protection · private endpoint", "managedBy": "platform", "lock": "CanNotDelete", "tags": { "owner": "m.rios", "cost-center": "CC-120", "environment": "prod" }, "connections": [] },
    { "id": "customers-prod/appi", "environmentId": "customers-prod", "resourceGroup": "rg-customers-prod", "logicalKey": "appi", "name": "appi-customers-prod", "type": "Application Insights", "sku": "Workspace-based", "config": "log-customers-prod", "managedBy": "platform", "tags": { "owner": "m.rios", "cost-center": "CC-120", "environment": "prod" }, "connections": [] },

    { "id": "logistics-dev/asp", "environmentId": "logistics-dev", "resourceGroup": "rg-logistics-dev", "logicalKey": "asp", "name": "asp-logistics-dev", "type": "App Service plan", "sku": "P1v3 × 1", "config": "Linux", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-330", "expires": "2027-12-31", "environment": "dev" }, "connections": [] },
    { "id": "logistics-dev/app-api", "environmentId": "logistics-dev", "resourceGroup": "rg-logistics-dev", "logicalKey": "app-api", "name": "app-logistics-api-dev", "type": "App Service", "sku": "on asp-logistics-dev", "config": "Managed identity · KV references", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-330", "expires": "2027-12-31", "environment": "dev" }, "connections": [ { "to": "logistics-dev/kv", "kind": "Key Vault references (managed identity)" } ] },
    { "id": "logistics-dev/func-sync", "environmentId": "logistics-dev", "resourceGroup": "rg-logistics-dev", "logicalKey": "func-sync", "name": "func-logistics-sync-dev", "type": "Function App", "sku": "Premium EP1", "config": "Service Bus trigger", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-330", "expires": "2027-12-31", "environment": "dev" }, "connections": [ { "to": "logistics-dev/kv", "kind": "Key Vault references (managed identity)" } ] },
    { "id": "logistics-dev/kv", "environmentId": "logistics-dev", "resourceGroup": "rg-logistics-dev", "logicalKey": "kv", "name": "kv-logistics-dev", "type": "Key Vault", "sku": "Standard", "config": "RBAC", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-330", "expires": "2027-12-31", "environment": "dev" }, "connections": [] },
    { "id": "logistics-test/asp", "environmentId": "logistics-test", "resourceGroup": "rg-logistics-test", "logicalKey": "asp", "name": "asp-logistics-test", "type": "App Service plan", "sku": "B1 × 1", "config": "Linux", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-330", "expires": "2027-03-31", "environment": "test" }, "connections": [] },
    { "id": "logistics-test/app-api", "environmentId": "logistics-test", "resourceGroup": "rg-logistics-test", "logicalKey": "app-api", "name": "app-logistics-api-test", "type": "App Service", "sku": "on asp-logistics-test", "config": "No identity · settings inline", "managedBy": "portal", "tags": { "owner": "m.rios", "cost-center": "CC-330", "expires": "2027-03-31", "environment": "test" }, "connections": [] },

    { "id": "reporting-dev/asp", "environmentId": "reporting-dev", "resourceGroup": "rg-reporting-dev", "logicalKey": "asp", "name": "asp-reporting-dev", "type": "App Service plan", "sku": "B1 × 1", "config": "Linux", "managedBy": "portal", "tags": { "owner": "d.perez", "cost-center": "CC-410", "expires": "2026-12-09", "environment": "dev" }, "connections": [] },
    { "id": "reporting-dev/app-reports", "environmentId": "reporting-dev", "resourceGroup": "rg-reporting-dev", "logicalKey": "app-reports", "name": "app-reporting-dev", "type": "App Service", "sku": "on asp-reporting-dev", "config": "Managed identity", "managedBy": "portal", "tags": { "owner": "d.perez", "cost-center": "CC-410", "expires": "2026-12-09", "environment": "dev" }, "connections": [ { "to": "reporting-dev/sqldb", "kind": "Azure SQL · Entra auth (managed identity)" } ] },
    { "id": "reporting-dev/sqldb", "environmentId": "reporting-dev", "resourceGroup": "rg-reporting-dev", "logicalKey": "sqldb", "name": "sql-reporting-dev/sqldb-reporting", "type": "Azure SQL database", "sku": "S1", "config": "SQL auth enabled", "managedBy": "portal", "tags": { "owner": "d.perez", "cost-center": "CC-410", "expires": "2026-12-09", "environment": "dev" }, "connections": [] },
    { "id": "reporting-dev/st-export", "environmentId": "reporting-dev", "resourceGroup": "rg-reporting-dev", "logicalKey": "st-export", "name": "stexporttmp0921", "type": "Storage account", "sku": "Standard_LRS", "config": "Created by hand for a one-off export", "managedBy": "portal", "tags": { "environment": "dev" }, "connections": [] },

    { "id": "collections-test/asp", "environmentId": "collections-test", "resourceGroup": "rg-collections-test", "logicalKey": "asp", "name": "asp-collections-test", "type": "App Service plan", "sku": "B2 × 1", "config": "Linux", "managedBy": "platform", "tags": { "owner": "a.costa", "cost-center": "CC-210", "expires": "2027-04-30", "environment": "test" }, "connections": [] },
    { "id": "collections-test/func-collect", "environmentId": "collections-test", "resourceGroup": "rg-collections-test", "logicalKey": "func-collect", "name": "func-collections-run-test", "type": "Function App", "sku": "Consumption", "config": "Timer", "managedBy": "platform", "tags": { "owner": "a.costa", "cost-center": "CC-210", "expires": "2027-04-30", "environment": "test" }, "connections": [] },
    { "id": "collections-prod/asp", "environmentId": "collections-prod", "resourceGroup": "rg-collections-prod", "logicalKey": "asp", "name": "asp-collections-prod", "type": "App Service plan", "sku": "P1v3 × 2", "config": "Linux", "managedBy": "platform", "tags": { "owner": "a.costa", "cost-center": "CC-210", "environment": "prod" }, "connections": [] },
    { "id": "collections-prod/app-api", "environmentId": "collections-prod", "resourceGroup": "rg-collections-prod", "logicalKey": "app-api", "name": "app-collections-api-prod", "type": "App Service", "sku": "on asp-collections-prod", "config": "Managed identity · KV references", "managedBy": "platform", "tags": { "owner": "a.costa", "cost-center": "CC-210", "environment": "prod" }, "connections": [ { "to": "collections-prod/kv", "kind": "Key Vault references (managed identity)" } ] },
    { "id": "collections-prod/kv", "environmentId": "collections-prod", "resourceGroup": "rg-collections-prod", "logicalKey": "kv", "name": "kv-collections-prod", "type": "Key Vault", "sku": "Premium", "config": "RBAC · purge protection", "managedBy": "platform", "lock": "CanNotDelete", "tags": { "owner": "a.costa", "cost-center": "CC-210", "environment": "prod" }, "connections": [] },

    { "id": "shared/vm-jumpbox", "environmentId": null, "resourceGroup": "rg-shared-tools", "logicalKey": "vm-jumpbox", "name": "vm-jumpbox-old", "type": "Virtual machine", "sku": "Standard_D2s_v3", "config": "Stopped (deallocated) since 2026-08-14", "managedBy": "portal", "tags": {}, "connections": [] },
    { "id": "shared/pip-legacy", "environmentId": null, "resourceGroup": "rg-shared-tools", "logicalKey": "pip-legacy", "name": "pip-legacy-gw", "type": "Public IP address", "sku": "Standard", "config": "Not attached to anything", "managedBy": "portal", "tags": { "environment": "shared" }, "connections": [] }
  ],

  "pricing": {
    "appServicePlan": { "B2": 110, "P1v3": 292, "P2v3": 584 },
    "sqlDatabase": { "S0": 15, "S1": 30, "S2": 75, "S3": 150 },
    "functionPlan": { "Consumption": 12, "EP1": 173 }
  },

  "budgets": [
    { "id": "bud-billing", "projectId": "billing", "monthly": 3500, "spentToDate": 412, "forecast": 2763, "alerts": [ 80, 100 ] },
    { "id": "bud-customers", "projectId": "customers", "monthly": 2800, "spentToDate": 371, "forecast": 2540, "alerts": [ 80, 100 ] },
    { "id": "bud-logistics", "projectId": "logistics", "monthly": 1200, "spentToDate": 88, "forecast": 640, "alerts": [ 80, 100 ] },
    { "id": "bud-reporting", "projectId": "reporting", "monthly": 900, "spentToDate": 141, "forecast": 980, "alerts": [ 80, 100 ] },
    { "id": "bud-collections", "projectId": "collections", "monthly": 1600, "spentToDate": 150, "forecast": 1050, "alerts": [ 80, 100 ] },
    { "id": "bud-treasury", "projectId": "treasury", "monthly": 800, "spentToDate": 0, "forecast": 0, "alerts": [ 80, 100 ] }
  ],

  "policies": [
    { "id": "pol-locations", "name": "Allowed locations", "effect": "Deny", "scope": "Management group: contoso", "description": "Only East US 2 and Central US.", "compliant": 61, "nonCompliant": 0 },
    { "id": "pol-tags", "name": "Require owner, cost-center and expires tags", "effect": "Deny", "scope": "Management group: contoso", "description": "New resources need owner, cost-center and expires (prod: owner and cost-center).", "compliant": 58, "nonCompliant": 3 },
    { "id": "pol-blob-public", "name": "Storage accounts should disable public blob access", "effect": "Deny", "scope": "Management group: contoso", "description": "Blocks anonymous read access to blob containers.", "compliant": 6, "nonCompliant": 1 },
    { "id": "pol-asp-skus", "name": "Allowed App Service plan SKUs", "effect": "Deny", "scope": "sub-contoso-nonprod", "description": "Non-prod: B1–B3, P1v3, P2v3. Larger SKUs need an exemption.", "compliant": 9, "nonCompliant": 0 },
    { "id": "pol-sql-entra", "name": "Azure SQL should use Microsoft Entra-only authentication", "effect": "Audit", "scope": "Management group: contoso", "description": "SQL logins with passwords are flagged.", "compliant": 5, "nonCompliant": 1 },
    { "id": "pol-kv-purge", "name": "Key Vaults should have soft delete and purge protection (prod)", "effect": "Audit", "scope": "sub-contoso-prod", "description": "Protects secrets from accidental or malicious deletion.", "compliant": 3, "nonCompliant": 0 },
    { "id": "pol-private-endpoints", "name": "SQL and Key Vault should use private endpoints (prod)", "effect": "Audit", "scope": "sub-contoso-prod", "description": "No public network access to data and secrets.", "compliant": 5, "nonCompliant": 0 },
    { "id": "pol-diagnostics", "name": "Send diagnostics to Log Analytics", "effect": "DeployIfNotExists", "scope": "Management group: contoso", "description": "Adds diagnostic settings to new resources automatically.", "compliant": 55, "nonCompliant": 6 },
    { "id": "pol-no-public-ip", "name": "Public IP addresses need an exemption", "effect": "Deny", "scope": "Management group: contoso", "description": "Unattached or unexpected public IPs are flagged.", "compliant": 0, "nonCompliant": 1 }
  ],

  "requests": [
    {
      "id": "PR-1040", "type": "InfraChange", "projectId": "billing", "title": "Add Service Bus namespace to dev", "sourceEnvironmentId": null, "targetEnvironmentId": "billing-dev",
      "requesterId": "u-mrios", "status": "Verified", "createdAt": "2026-11-20T13:40:00Z", "submittedAt": "2026-11-20T14:10:00Z", "currentVersion": 1, "blueprint": null,
      "versions": [ { "no": 1, "createdAt": "2026-11-20T13:40:00Z", "createdBy": "u-assistant", "reason": "Initial proposal", "template": "billing-dev.bicep", "params": {},
        "whatIf": [ { "resource": "sb-billing-dev", "type": "Service Bus namespace", "change": "Create", "detail": "Standard tier, local auth disabled" }, { "resource": "app-billing-api-dev", "type": "App Service", "change": "Modify", "detail": "Role assignment Azure Service Bus Data Sender" } ],
        "steps": [ { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." }, { "command": "az deployment group what-if -g rg-billing-dev --template-file billing-dev.bicep --parameters @dev.params.json", "explanation": "Preview only; changes nothing." }, { "command": "az stack group create --name stack-billing-dev -g rg-billing-dev --template-file billing-dev.bicep --parameters @dev.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-billing-dev): creates the namespace and the app's Azure Service Bus Data Sender role assignment together. Roll back by redeploying the last good version to the same stack." }, { "command": "az deployment group what-if -g rg-billing-dev --template-file billing-dev.bicep --parameters @dev.params.json", "explanation": "Verification: should come back empty." } ],
        "reviewer": { "level": "green", "summary": "No risks found", "findings": [ { "level": "ok", "title": "Local auth disabled", "detail": "Apps use managed identity; no connection strings." }, { "level": "ok", "title": "Role assignment in the template", "detail": "Deployed with the namespace, so it rolls back with it." } ] },
        "policy": [ { "rule": "Allowed locations", "result": "Pass", "detail": "East US 2" }, { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center, expires" } ],
        "cost": { "currentMonthly": 680, "newMonthly": 690 }, "clonePlan": [], "bicep": [ "// billing-dev.bicep (excerpt)", "resource sb 'Microsoft.ServiceBus/namespaces@2022-10-01-preview' = {", "  name: 'sb-billing-dev'", "  location: 'eastus2'", "  sku: { name: 'Standard' }", "  properties: { disableLocalAuth: true }", "}", "", "resource api 'Microsoft.Web/sites@2023-12-01' existing = {", "  name: 'app-billing-api-dev'", "}", "", "// Azure Service Bus Data Sender for the API's managed identity", "resource sbSender 'Microsoft.Authorization/roleAssignments@2022-04-01' = {", "  name: guid(sb.id, api.id, 'sb-data-sender')", "  scope: sb", "  properties: {", "    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '69a216fc-b8fb-44d8-bc22-1f3c2cd27a39')", "    principalId: api.identity.principalId", "    principalType: 'ServicePrincipal'", "  }", "}" ] } ],
      "decisions": [ { "versionNo": 1, "userId": "u-srojo", "decision": "Approved", "slot": "devops", "mode": "Manual", "at": "2026-11-20T15:02:00Z", "comment": "" } ],
      "reviewerChat": [], "runs": [ { "versionNo": 1, "mode": "Manual", "status": "Succeeded", "startedAt": "2026-11-20T15:10:00Z", "finishedAt": "2026-11-20T15:22:00Z", "steps": [ "done", "done", "done", "done" ], "verification": { "status": "Empty", "at": "2026-11-20T15:30:00Z", "diff": [] } } ]
    },
    {
      "id": "PR-1031", "type": "InfraChange", "projectId": "collections", "title": "Add Collections Function to test", "sourceEnvironmentId": null, "targetEnvironmentId": "collections-test",
      "requesterId": "u-acosta", "status": "Verified", "createdAt": "2026-11-25T10:00:00Z", "submittedAt": "2026-11-25T10:20:00Z", "currentVersion": 2, "blueprint": null,
      "versions": [
        { "no": 1, "createdAt": "2026-11-25T10:00:00Z", "createdBy": "u-assistant", "reason": "Initial proposal", "template": "collections-test.bicep", "params": {}, "whatIf": [ { "resource": "func-collections-run-test", "type": "Function App", "change": "Create", "detail": "Premium EP1" } ], "steps": [ { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." }, { "command": "az deployment group what-if -g rg-collections-test --template-file collections-test.bicep --parameters @test.params.json", "explanation": "Preview only; changes nothing." }, { "command": "az stack group create --name stack-collections-test -g rg-collections-test --template-file collections-test.bicep --parameters @test.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-collections-test): creates the Function on Premium EP1 with its identity and settings." }, { "command": "az deployment group what-if -g rg-collections-test --template-file collections-test.bicep --parameters @test.params.json", "explanation": "Verification: should come back empty." } ], "reviewer": { "level": "yellow", "summary": "1 warning", "findings": [ { "level": "warn", "title": "Premium plan in test", "detail": "Consumption is enough for a timer job." } ] }, "policy": [], "cost": { "currentMonthly": 120, "newMonthly": 293 }, "clonePlan": [], "bicep": [ "// collections-test.bicep (excerpt)", "param funcPlan string = 'EP1'", "", "module fn 'modules/function.bicep' = {", "  name: 'func-collect'", "  params: {", "    name: 'func-collections-run-test'", "    plan: funcPlan", "    trigger: 'Timer'", "    identity: 'SystemAssigned'", "  }", "}" ] },
        { "no": 2, "createdAt": "2026-11-25T14:00:00Z", "createdBy": "u-assistant", "reason": "Approver asked for the Consumption plan", "template": "collections-test.bicep", "params": {}, "whatIf": [ { "resource": "func-collections-run-test", "type": "Function App", "change": "Create", "detail": "Consumption" } ], "steps": [ { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." }, { "command": "az deployment group what-if -g rg-collections-test --template-file collections-test.bicep --parameters @test.params.json", "explanation": "Preview only; changes nothing." }, { "command": "az stack group create --name stack-collections-test -g rg-collections-test --template-file collections-test.bicep --parameters @test.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-collections-test): creates the Function on Consumption (funcPlan = Consumption) with its identity and settings." }, { "command": "az deployment group what-if -g rg-collections-test --template-file collections-test.bicep --parameters @test.params.json", "explanation": "Verification: should come back empty." } ], "reviewer": { "level": "green", "summary": "No risks found", "findings": [ { "level": "ok", "title": "Consumption plan", "detail": "Cheapest option for a nightly job." } ] }, "policy": [ { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center, expires" } ], "cost": { "currentMonthly": 120, "newMonthly": 132 }, "clonePlan": [], "bicep": [ "// collections-test.bicep (excerpt)", "param funcPlan string = 'Consumption'", "", "module fn 'modules/function.bicep' = {", "  name: 'func-collect'", "  params: {", "    name: 'func-collections-run-test'", "    plan: funcPlan", "    trigger: 'Timer'", "    identity: 'SystemAssigned'", "  }", "}" ] }
      ],
      "decisions": [ { "versionNo": 1, "userId": "u-srojo", "decision": "ChangesRequested", "at": "2026-11-25T11:30:00Z", "comment": "Use Consumption; it's a nightly job." }, { "versionNo": 2, "userId": "u-lgomez", "decision": "Approved", "slot": "devops", "mode": "Manual", "at": "2026-11-26T09:10:00Z", "comment": "Covering for Sebastián." } ],
      "reviewerChat": [], "runs": [ { "versionNo": 2, "mode": "Manual", "status": "Succeeded", "startedAt": "2026-11-26T09:30:00Z", "finishedAt": "2026-11-26T09:41:00Z", "steps": [ "done", "done", "done", "done" ], "verification": { "status": "Empty", "at": "2026-11-26T10:00:00Z", "diff": [] } } ]
    },
    {
      "id": "PR-1043", "type": "InfraChange", "projectId": "customers", "title": "Raise Customers test plan to P2v3 for load tests", "sourceEnvironmentId": null, "targetEnvironmentId": "customers-test",
      "requesterId": "u-mrios", "status": "Verified", "createdAt": "2026-11-26T16:00:00Z", "submittedAt": "2026-11-26T16:05:00Z", "currentVersion": 1, "blueprint": null,
      "versions": [ { "no": 1, "createdAt": "2026-11-26T16:00:00Z", "createdBy": "u-assistant", "reason": "Initial proposal", "template": "customers-test.bicep", "params": {}, "whatIf": [ { "resource": "asp-customers-test", "type": "App Service plan", "change": "Modify", "detail": "SKU P1v3 × 2 → P2v3 × 3" } ], "steps": [ { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." }, { "command": "az deployment group what-if -g rg-customers-test --template-file customers-test.bicep --parameters @test.params.json", "explanation": "Preview only; changes nothing." }, { "command": "az stack group create --name stack-customers-test -g rg-customers-test --template-file customers-test.bicep --parameters @test.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-customers-test): aspSku = P2v3 and aspCapacity = 3 scale the plan up and out for the load test. To scale back, redeploy the previous version." }, { "command": "az deployment group what-if -g rg-customers-test --template-file customers-test.bicep --parameters @test.params.json", "explanation": "Verification: should come back empty." } ], "reviewer": { "level": "yellow", "summary": "1 warning", "findings": [ { "level": "warn", "title": "Cost +USD 1,168/mo", "detail": "P1v3 × 2 → P2v3 × 3. Remember to scale back after the load test." } ] }, "policy": [ { "rule": "Allowed App Service plan SKUs", "result": "Pass", "detail": "P2v3 allowed" } ], "cost": { "currentMonthly": 700, "newMonthly": 1868 }, "clonePlan": [], "bicep": [ "// customers-test.bicep (excerpt)", "param aspSku string = 'P2v3'", "param aspCapacity int = 3", "", "resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {", "  name: 'asp-customers-test'", "  location: 'eastus2'", "  kind: 'linux'", "  sku: { name: aspSku, capacity: aspCapacity }", "  properties: { reserved: true }", "}" ] } ],
      "decisions": [ { "versionNo": 1, "userId": "u-srojo", "decision": "Approved", "slot": "devops", "mode": "Manual", "at": "2026-11-27T08:40:00Z", "comment": "OK for two weeks." } ],
      "reviewerChat": [], "runs": [ { "versionNo": 1, "mode": "Manual", "status": "Succeeded", "startedAt": "2026-11-27T08:50:00Z", "finishedAt": "2026-11-27T08:58:00Z", "steps": [ "done", "done", "done", "done" ], "verification": { "status": "Empty", "at": "2026-11-27T09:12:00Z", "diff": [] } } ]
    },
    {
      "id": "PR-1035", "type": "InfraChange", "projectId": "logistics", "title": "Retire old Logistics test resources", "sourceEnvironmentId": null, "targetEnvironmentId": "logistics-test",
      "requesterId": "u-mrios", "status": "Verified", "createdAt": "2026-11-27T11:00:00Z", "submittedAt": "2026-11-27T11:10:00Z", "currentVersion": 1, "blueprint": null,
      "versions": [ { "no": 1, "createdAt": "2026-11-27T11:00:00Z", "createdBy": "u-assistant", "reason": "Initial proposal", "template": "logistics-test.bicep", "params": {}, "whatIf": [ { "resource": "kv-logistics-test", "type": "Key Vault", "change": "Delete", "detail": "Soft delete keeps it recoverable for 90 days" }, { "resource": "func-logistics-old-test", "type": "Function App", "change": "Delete", "detail": "Unused since August" } ], "steps": [ { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." }, { "command": "az resource list -g rg-logistics-test --query \"[?name=='kv-logistics-test' || name=='func-logistics-old-test']\" -o table", "explanation": "Preview: lists exactly the 2 resources that will be deleted. No template manages them, so there is no what-if." }, { "command": "az resource delete --ids $(az resource list -g rg-logistics-test --query \"[?name=='kv-logistics-test' || name=='func-logistics-old-test'].id\" -o tsv)", "explanation": "Both were made by hand and no template or stack owns them, so a deployment can't delete them. One command deletes both. The vault is soft-deleted: recoverable for 90 days, and its name stays reserved.", "tone": "danger", "outOfBand": true }, { "command": "az resource list -g rg-logistics-test --query \"[?name=='kv-logistics-test' || name=='func-logistics-old-test']\" -o table", "explanation": "Verification: should come back empty." } ], "reviewer": { "level": "yellow", "summary": "1 warning", "findings": [ { "level": "warn", "title": "Vault name stays reserved", "detail": "A soft-deleted vault keeps its name for 90 days unless purged." }, { "level": "info", "title": "Out-of-band delete", "detail": "Not a deployment: nothing to roll back. The vault stays recoverable through soft delete; the Function has no data." } ] }, "policy": [], "cost": { "currentMonthly": 160, "newMonthly": 120 }, "clonePlan": [], "bicep": [ "// No template: kv-logistics-test and func-logistics-old-test were created by hand.", "// A deployment can only delete what a template or stack manages, so this request deletes them", "// directly (out-of-band step 3). Nothing else in rg-logistics-test is touched." ] } ],
      "decisions": [ { "versionNo": 1, "userId": "u-srojo", "decision": "Approved", "slot": "devops", "mode": "Manual", "at": "2026-11-28T16:20:00Z", "comment": "" } ],
      "reviewerChat": [], "runs": [ { "versionNo": 1, "mode": "Manual", "status": "Succeeded", "startedAt": "2026-11-28T16:30:00Z", "finishedAt": "2026-11-28T16:36:00Z", "steps": [ "done", "done", "done", "done" ], "verification": { "status": "Empty", "at": "2026-11-28T16:40:00Z", "diff": [] } } ]
    },
    {
      "id": "PR-1038", "type": "InfraChange", "projectId": "reporting", "title": "Open Reporting SQL firewall for a BI tool (dev)", "sourceEnvironmentId": null, "targetEnvironmentId": "reporting-dev",
      "requesterId": "u-dperez", "status": "Rejected", "createdAt": "2026-12-01T09:30:00Z", "submittedAt": "2026-12-01T09:40:00Z", "currentVersion": 1, "blueprint": null,
      "versions": [ { "no": 1, "createdAt": "2026-12-01T09:30:00Z", "createdBy": "u-assistant", "reason": "Initial proposal", "template": "reporting-dev.bicep", "params": {}, "whatIf": [ { "resource": "sql-reporting-dev/firewallRules/AllowAll", "type": "SQL firewall rule", "change": "Create", "detail": "0.0.0.0 – 255.255.255.255" } ], "steps": [ { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." }, { "command": "az deployment group what-if -g rg-reporting-dev --template-file reporting-dev.bicep --parameters @dev.params.json", "explanation": "Preview only; changes nothing." }, { "command": "az stack group create --name stack-reporting-dev -g rg-reporting-dev --template-file reporting-dev.bicep --parameters @dev.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-reporting-dev): the sqlFirewallRules parameter adds AllowAll (0.0.0.0 – 255.255.255.255), which opens the server to the internet.", "tone": "danger" }, { "command": "az deployment group what-if -g rg-reporting-dev --template-file reporting-dev.bicep --parameters @dev.params.json", "explanation": "Verification: should come back empty." } ], "reviewer": { "level": "red", "summary": "1 high risk", "findings": [ { "level": "danger", "title": "Database open to the internet", "detail": "sqlFirewallRules contains AllowAll. Use the private endpoint through the VPN instead." } ] }, "policy": [ { "rule": "No public network access", "result": "Block", "detail": "Firewall rule 0.0.0.0/0 in sqlFirewallRules" } ], "cost": { "currentMonthly": 210, "newMonthly": 210 }, "clonePlan": [], "bicep": [ "// reporting-dev.bicep (excerpt)", "param sqlFirewallRules array = [", "  { name: 'AllowAll', start: '0.0.0.0', end: '255.255.255.255' }   // opens the server to the internet", "]", "", "resource sql 'Microsoft.Sql/servers@2023-08-01-preview' existing = {", "  name: 'sql-reporting-dev'", "}", "", "resource rules 'Microsoft.Sql/servers/firewallRules@2023-08-01-preview' = [for r in sqlFirewallRules: {", "  parent: sql", "  name: r.name", "  properties: { startIpAddress: r.start, endIpAddress: r.end }", "}]" ] } ],
      "decisions": [ { "versionNo": 1, "userId": "u-srojo", "decision": "Rejected", "at": "2026-12-01T11:05:00Z", "comment": "Opening SQL to 0.0.0.0/0 is not allowed. Connect the BI tool through the VPN and the private endpoint." } ],
      "reviewerChat": [], "runs": []
    },
    {
      "id": "PR-1037", "type": "InfraChange", "projectId": "collections", "title": "Scale out Collections API to 3 instances (prod)", "sourceEnvironmentId": null, "targetEnvironmentId": "collections-prod",
      "requesterId": "u-srojo", "status": "InReview", "createdAt": "2026-12-03T15:20:00Z", "submittedAt": "2026-12-03T15:30:00Z", "currentVersion": 1, "blueprint": null,
      "versions": [ { "no": 1, "createdAt": "2026-12-03T15:20:00Z", "createdBy": "u-assistant", "reason": "Initial proposal", "template": "collections-prod.bicep", "params": {},
        "whatIf": [ { "resource": "asp-collections-prod", "type": "App Service plan", "change": "Modify", "detail": "Instances 2 → 3 (no restart)" }, { "resource": "app-collections-api-prod", "type": "App Service", "change": "NoChange", "detail": "" }, { "resource": "kv-collections-prod", "type": "Key Vault", "change": "NoChange", "detail": "Lock CanNotDelete kept" } ],
        "steps": [ { "command": "az account set --subscription sub-contoso-prod", "explanation": "Switches to the production subscription." }, { "command": "az deployment group what-if -g rg-collections-prod --template-file collections-prod.bicep --parameters @prod.params.json", "explanation": "Preview only." }, { "command": "az stack group create --name stack-collections-prod -g rg-collections-prod --template-file collections-prod.bicep --parameters @prod.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-collections-prod): aspCapacity 2 → 3 adds one instance. No restart; traffic spreads automatically. The Key Vault lock is declared in the template and stays." }, { "command": "az deployment group what-if -g rg-collections-prod --template-file collections-prod.bicep --parameters @prod.params.json", "explanation": "Verification: should come back empty." } ],
        "reviewer": { "level": "yellow", "summary": "1 warning", "findings": [ { "level": "warn", "title": "Cost +USD 292/mo", "detail": "Month-end collections peak justifies it; consider autoscale rules instead of a fixed count." }, { "level": "ok", "title": "No restart", "detail": "Scale-out adds an instance without restarting the app." }, { "level": "ok", "title": "Locks untouched", "detail": "No lock is removed." } ] },
        "policy": [ { "rule": "Allowed locations", "result": "Pass", "detail": "East US 2" }, { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center" }, { "rule": "Production change", "result": "Warn", "detail": "Requester is the DevOps approver: needs two other production approvers" } ],
        "cost": { "currentMonthly": 1010, "newMonthly": 1302 }, "clonePlan": [],
        "bicep": [ "// collections-prod.bicep (excerpt)", "param aspCapacity int = 3   // was 2", "", "resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {", "  name: 'asp-collections-prod'", "  location: 'eastus2'", "  kind: 'linux'", "  sku: { name: 'P1v3', capacity: aspCapacity }", "  properties: { reserved: true }", "}", "", "resource kv 'Microsoft.KeyVault/vaults@2023-07-01' existing = {", "  name: 'kv-collections-prod'", "}", "", "// Locks are part of the template: every deployment keeps them in place", "resource kvLock 'Microsoft.Authorization/locks@2020-05-01' = {", "  name: 'lock-kv-collections-prod'", "  scope: kv", "  properties: { level: 'CanNotDelete' }", "}" ] } ],
      "decisions": [], "reviewerChat": [], "runs": []
    },
    {
      "id": "PR-1039", "type": "InfraChange", "projectId": "reporting", "title": "New Storage account for Reporting exports (dev)", "sourceEnvironmentId": null, "targetEnvironmentId": "reporting-dev",
      "requesterId": "u-dperez", "status": "InReview", "createdAt": "2026-12-04T08:50:00Z", "submittedAt": "2026-12-04T08:58:00Z", "currentVersion": 1, "blueprint": null,
      "versions": [ { "no": 1, "createdAt": "2026-12-04T08:50:00Z", "createdBy": "u-assistant", "reason": "Initial proposal", "template": "reporting-dev.bicep", "params": {},
        "whatIf": [ { "resource": "streportingexpdev", "type": "Storage account", "change": "Create", "detail": "Standard_LRS · public access off · private endpoint" }, { "resource": "app-reporting-dev", "type": "App Service", "change": "Modify", "detail": "Role assignment Storage Blob Data Contributor" } ],
        "steps": [ { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." }, { "command": "az deployment group what-if -g rg-reporting-dev --template-file reporting-dev.bicep --parameters @dev.params.json", "explanation": "Preview only; changes nothing." }, { "command": "az stack group create --name stack-reporting-dev -g rg-reporting-dev --template-file reporting-dev.bicep --parameters @dev.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-reporting-dev): creates the account with tags and private endpoint, and the app's Storage Blob Data Contributor role assignment. Hand-made resources not in the template (stexporttmp0921) are left alone." }, { "command": "az deployment group what-if -g rg-reporting-dev --template-file reporting-dev.bicep --parameters @dev.params.json", "explanation": "Verification: should come back empty." } ],
        "reviewer": { "level": "yellow", "summary": "1 warning", "findings": [ { "level": "warn", "title": "Name doesn't follow the convention", "detail": "streportingexpdev: the convention st{code}{env} gives streportingdev." },
            { "level": "ok", "title": "Public access off", "detail": "Private endpoint only." }, { "level": "ok", "title": "Replaces a hand-made account", "detail": "stexporttmp0921 (no owner tag) can be deleted afterwards." } ] },
        "policy": [ { "rule": "Allowed locations", "result": "Pass", "detail": "East US 2" }, { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center, expires" }, { "rule": "Public blob access disabled", "result": "Pass", "detail": "" } ],
        "cost": { "currentMonthly": 210, "newMonthly": 228 }, "clonePlan": [],
        "bicep": [ "// reporting-dev.bicep (excerpt)", "resource st 'Microsoft.Storage/storageAccounts@2023-05-01' = {", "  name: 'streportingexpdev'", "  location: 'eastus2'", "  kind: 'StorageV2'", "  sku: { name: 'Standard_LRS' }", "  properties: { allowBlobPublicAccess: false, publicNetworkAccess: 'Disabled' }", "}", "", "resource app 'Microsoft.Web/sites@2023-12-01' existing = {", "  name: 'app-reporting-dev'", "}", "", "// Storage Blob Data Contributor for the app's managed identity", "resource blobContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {", "  name: guid(st.id, app.id, 'blob-data-contributor')", "  scope: st", "  properties: {", "    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'ba92f5b4-2d11-453d-a403-e96b0029c9fe')", "    principalId: app.identity.principalId", "    principalType: 'ServicePrincipal'", "  }", "}" ] } ],
      "decisions": [], "reviewerChat": [], "runs": []
    },
    {
      "id": "PR-1041", "type": "NewProject", "projectId": "treasury", "title": "New project: Treasury (dev, golden path)", "sourceEnvironmentId": null, "targetEnvironmentId": null, "targetLabel": "rg-treasury-dev",
      "requesterId": "u-acosta", "status": "InReview", "createdAt": "2026-12-03T09:10:00Z", "submittedAt": "2026-12-03T09:20:00Z", "currentVersion": 1, "blueprint": null, "runWhenApproved": true,
      "versions": [ { "no": 1, "createdAt": "2026-12-03T09:10:00Z", "createdBy": "u-assistant", "reason": "Golden path: standard stack", "template": "golden-path/new-project.bicep", "params": { "code": "treasury" },
        "whatIf": [ { "resource": "rg-treasury-dev", "type": "Resource group", "change": "Create", "detail": "Tags owner, cost-center, expires" }, { "resource": "app-treasury-api-dev", "type": "App Service", "change": "Create", "detail": "Managed identity" }, { "resource": "sql-treasury-dev/sqldb-treasury", "type": "Azure SQL database", "change": "Create", "detail": "Entra-only auth" }, { "resource": "kv-treasury-dev", "type": "Key Vault", "change": "Create", "detail": "RBAC" }, { "resource": "appi-treasury-dev", "type": "Application Insights", "change": "Create", "detail": "Workspace-based" }, { "resource": "id-treasury-dev-pipeline", "type": "Managed identity", "change": "Create", "detail": "Federated credential for sc-treasury-dev · Contributor on rg-treasury-dev" }, { "resource": "sc-treasury-dev", "type": "Azure DevOps service connection", "change": "Create", "detail": "Workload identity federation · created in Azure DevOps after the deployment (not an Azure resource)" } ],
        "steps": [ { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." }, { "command": "az deployment sub what-if --location eastus2 --template-file golden-path/new-project.bicep --parameters @golden-path/treasury-dev.params.json", "explanation": "Preview only. Subscription scope, because the resource group itself is part of the template." }, { "command": "az stack sub create --name stack-treasury-dev --location eastus2 --template-file golden-path/new-project.bicep --parameters @golden-path/treasury-dev.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-treasury-dev): the resource group with its mandatory tags and the whole standard stack, including managed identities, role assignments, Key Vault and the pipeline identity with its federated credential." }, { "command": "az devops service-endpoint create --service-endpoint-configuration sc-treasury-dev.json --organization https://dev.azure.com/contoso --project Treasury", "explanation": "The service connection lives in Azure DevOps, not in Azure, so Bicep can't create it. sc-treasury-dev.json (generated with the request) uses scheme WorkloadIdentityFederation and the client id of id-treasury-dev-pipeline, so there is no secret. az devops service-endpoint azurerm create can't create a federated connection.", "tone": "warn", "outOfBand": true }, { "command": "az deployment sub what-if --location eastus2 --template-file golden-path/new-project.bicep --parameters @golden-path/treasury-dev.params.json", "explanation": "Verification: should come back empty." } ],
        "reviewer": { "level": "green", "summary": "Standard template, no deviations", "findings": [ { "level": "ok", "title": "Golden path unchanged", "detail": "Only name, owner and cost center differ from the standard template." }, { "level": "ok", "title": "No secrets", "detail": "Managed identities and workload identity federation." } ] },
        "policy": [ { "rule": "Allowed locations", "result": "Pass", "detail": "East US 2" }, { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center, expires" }, { "rule": "SQL Entra-only authentication", "result": "Pass", "detail": "" } ],
        "cost": { "currentMonthly": 0, "newMonthly": 236 }, "clonePlan": [], "bicep": [ "// golden-path/new-project.bicep with code = 'treasury' · subscription scope", "targetScope = 'subscription'", "param code string = 'treasury'", "param env string = 'dev'", "param tags object = { owner: 'a.costa', 'cost-center': 'CC-210', expires: '2027-06-30', environment: env }", "", "resource rg 'Microsoft.Resources/resourceGroups@2024-03-01' = {", "  name: 'rg-${code}-${env}'", "  location: 'eastus2'", "  tags: tags", "}", "", "module stack 'modules/standard-stack.bicep' = {", "  name: 'stack-${code}-${env}'", "  scope: rg", "  params: {", "    code: code", "    env: env", "    sqlAuth: 'EntraOnly'", "    managedIdentities: true          // system-assigned on both apps", "    roleAssignments: true            // Key Vault Secrets User, Storage Blob Data Contributor", "    pipelineIdentity: 'id-${code}-${env}-pipeline'   // federated credential for sc-${code}-${env}, Contributor on the RG", "    tags: tags", "  }", "}" ] } ],
      "decisions": [], "reviewerChat": [], "runs": []
    },
    {
      "id": "PR-1046", "type": "InfraChange", "projectId": "logistics", "title": "Make test match dev — Logistics", "sourceEnvironmentId": "logistics-dev", "targetEnvironmentId": "logistics-test",
      "requesterId": "u-mrios", "status": "Approved", "createdAt": "2026-12-03T14:30:00Z", "submittedAt": "2026-12-03T14:40:00Z", "currentVersion": 2, "blueprint": "logisticsTestMatchDev",
      "versions": [], "seedVariants": [ "v1", "v2" ],
      "decisions": [ { "versionNo": 1, "userId": "u-srojo", "decision": "ChangesRequested", "at": "2026-12-03T16:00:00Z", "comment": "Use the Consumption plan for the sync Function in test; EP1 isn't needed there." }, { "versionNo": 2, "userId": "u-srojo", "decision": "Approved", "slot": "devops", "mode": "Manual", "at": "2026-12-04T08:50:00Z", "comment": "Looks good. I'll run it this morning." } ],
      "reviewerChat": [], "runs": []
    },
    {
      "id": "PR-1047", "type": "InfraChange", "projectId": "billing", "title": "Add Redis cache to Billing dev", "sourceEnvironmentId": null, "targetEnvironmentId": "billing-dev",
      "requesterId": "u-mrios", "status": "Draft", "createdAt": "2026-12-03T12:00:00Z", "submittedAt": null, "currentVersion": 1, "blueprint": null,
      "versions": [ { "no": 1, "createdAt": "2026-12-03T12:00:00Z", "createdBy": "u-assistant", "reason": "Draft saved from chat", "template": "billing-dev.bicep", "params": {},
        "whatIf": [ { "resource": "redis-billing-dev", "type": "Azure Cache for Redis", "change": "Create", "detail": "Basic C0 · Entra auth · private endpoint" } ],
        "steps": [ { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." }, { "command": "az deployment group what-if -g rg-billing-dev --template-file billing-dev.bicep --parameters @dev.params.json", "explanation": "Preview only; changes nothing." }, { "command": "az stack group create --name stack-billing-dev -g rg-billing-dev --template-file billing-dev.bicep --parameters @dev.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-billing-dev): creates the cache with Entra authentication (no access keys) and its private endpoint." }, { "command": "az deployment group what-if -g rg-billing-dev --template-file billing-dev.bicep --parameters @dev.params.json", "explanation": "Verification: should come back empty." } ],
        "reviewer": { "level": "green", "summary": "No risks found", "findings": [ { "level": "ok", "title": "Access keys disabled", "detail": "Apps authenticate with managed identity." } ] },
        "policy": [ { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center, expires" } ], "cost": { "currentMonthly": 690, "newMonthly": 706 }, "clonePlan": [],
        "bicep": [ "resource redis 'Microsoft.Cache/redis@2024-03-01' = {", "  name: 'redis-billing-dev'", "  location: 'eastus2'", "  properties: { sku: { name: 'Basic', family: 'C', capacity: 0 }, disableAccessKeyAuthentication: true }", "}" ] } ],
      "decisions": [], "reviewerChat": [], "runs": []
    }
  ],

  "accessRequests": [
    { "id": "AR-201", "requesterId": "u-mrios", "resourceGroup": "rg-billing-dev", "projectId": "billing", "role": "Contributor", "durationHours": 4, "justification": "Debug a failing deployment slot swap.", "status": "Expired", "requestedAt": "2026-11-18T13:00:00Z", "decidedBy": "u-srojo", "decidedAt": "2026-11-18T13:12:00Z", "activatedAt": "2026-11-18T13:12:00Z", "expiresAt": "2026-11-18T17:12:00Z", "breakGlass": false },
    { "id": "AR-205", "requesterId": "u-mrios", "resourceGroup": "rg-billing-prod", "projectId": "billing", "role": "Reader", "durationHours": 720, "justification": "Read-only access to follow the invoice engine rollout.", "status": "Active", "requestedAt": "2026-11-30T10:00:00Z", "decidedBy": "u-srojo", "decidedAt": "2026-11-30T10:30:00Z", "activatedAt": "2026-11-30T10:30:00Z", "expiresAt": "2026-12-30T10:30:00Z", "breakGlass": false },
    { "id": "AR-208", "requesterId": "u-dperez", "resourceGroup": "rg-customers-test", "projectId": "customers", "role": "Contributor", "durationHours": 8, "justification": "Reproduce the slot swap timeout before the load test ends.", "status": "Pending", "requestedAt": "2026-12-04T09:15:00Z", "decidedBy": null, "decidedAt": null, "activatedAt": null, "expiresAt": null, "breakGlass": false },
    { "id": "BG-17", "requesterId": "u-dperez", "resourceGroup": "rg-billing-prod", "projectId": "billing", "role": "Owner (emergency)", "durationHours": 1, "justification": "INC-4471: invoice PDFs failing in prod. Needed to toggle the invoice engine flag.", "incident": "INC-4471", "status": "Expired", "requestedAt": "2026-12-02T22:05:00Z", "decidedBy": "auto (break-glass)", "decidedAt": "2026-12-02T22:05:00Z", "activatedAt": "2026-12-02T22:05:00Z", "expiresAt": "2026-12-02T23:05:00Z", "breakGlass": true,
      "followUp": { "status": "Open", "dueAt": "2026-12-03T22:05:00Z", "task": "Reconcile the drift left on app-billing-api-prod (adopt into template or revert).", "resourceId": "billing-prod/app-api" } }
  ],

  "events": [
    { "id": "ev-001", "at": "2026-11-20T14:10:00Z", "type": "Submitted", "actorId": "u-mrios", "projectId": "billing", "requestId": "PR-1040", "summary": "Submitted v1: Add Service Bus namespace to dev" },
    { "id": "ev-002", "at": "2026-11-20T15:02:00Z", "type": "Approved", "actorId": "u-srojo", "projectId": "billing", "requestId": "PR-1040", "summary": "Approved v1 · manual mode" },
    { "id": "ev-003", "at": "2026-11-20T15:30:00Z", "type": "Verified", "actorId": "u-platform", "projectId": "billing", "requestId": "PR-1040", "summary": "Verification what-if empty · Verified" },
    { "id": "ev-004", "at": "2026-11-25T11:30:00Z", "type": "ChangesRequested", "actorId": "u-srojo", "projectId": "collections", "requestId": "PR-1031", "summary": "Changes requested on v1: use Consumption" },
    { "id": "ev-005", "at": "2026-11-26T09:10:00Z", "type": "Approved", "actorId": "u-lgomez", "projectId": "collections", "requestId": "PR-1031", "summary": "Approved v2 as backup approver" },
    { "id": "ev-006", "at": "2026-11-26T10:00:00Z", "type": "Verified", "actorId": "u-platform", "projectId": "collections", "requestId": "PR-1031", "summary": "Verification what-if empty · Verified" },
    { "id": "ev-007", "at": "2026-11-27T09:12:00Z", "type": "Verified", "actorId": "u-platform", "projectId": "customers", "requestId": "PR-1043", "summary": "Customers test plan at P2v3 × 3 · Verified" },
    { "id": "ev-011", "at": "2026-11-28T16:40:00Z", "type": "Verified", "actorId": "u-platform", "projectId": "logistics", "requestId": "PR-1035", "summary": "Old Logistics test resources retired; kv-logistics-test soft-deleted (name reserved 90 days)" },
    { "id": "ev-012", "at": "2026-11-30T10:30:00Z", "type": "AccessGranted", "actorId": "u-srojo", "projectId": "billing", "accessId": "AR-205", "summary": "Reader on rg-billing-prod granted to Martina Ríos for 30 days" },
    { "id": "ev-013", "at": "2026-12-01T11:05:00Z", "type": "Rejected", "actorId": "u-srojo", "projectId": "reporting", "requestId": "PR-1038", "summary": "Rejected v1: SQL firewall open to the internet" },
    { "id": "ev-008", "at": "2026-12-02T22:05:00Z", "type": "BreakGlass", "actorId": "u-dperez", "projectId": "billing", "accessId": "BG-17", "environmentId": "billing-prod", "summary": "Emergency elevation BG-17: Owner on rg-billing-prod for 1 h · INC-4471 · follow-up required", "related": [ "ev-009", "ev-010" ] },
    { "id": "ev-009", "at": "2026-12-02T22:14:00Z", "type": "PortalChange", "actorId": "u-dperez", "projectId": "billing", "environmentId": "billing-prod", "resourceId": "billing-prod/app-api", "summary": "App setting Features__NewInvoiceEngine changed in the Azure portal during break-glass BG-17 (from Activity Log)", "related": [ "ev-008", "ev-010" ] },
    { "id": "ev-010", "at": "2026-12-03T06:00:00Z", "type": "DriftDetected", "actorId": "u-platform", "projectId": "billing", "environmentId": "billing-prod", "resourceId": "billing-prod/app-api", "summary": "Drift: app-billing-api-prod changed outside the platform (1 app setting)", "related": [ "ev-008", "ev-009" ] },
    { "id": "ev-014", "at": "2026-12-03T09:20:00Z", "type": "Submitted", "actorId": "u-acosta", "projectId": "treasury", "requestId": "PR-1041", "summary": "Submitted v1: New project Treasury (golden path, dev)" },
    { "id": "ev-015", "at": "2026-12-03T12:00:00Z", "type": "DraftSaved", "actorId": "u-mrios", "projectId": "billing", "requestId": "PR-1047", "summary": "Draft saved: Add Redis cache to Billing dev" },
    { "id": "ev-016", "at": "2026-12-03T14:40:00Z", "type": "Submitted", "actorId": "u-mrios", "projectId": "logistics", "requestId": "PR-1046", "summary": "Submitted v1: Make test match dev — Logistics" },
    { "id": "ev-017", "at": "2026-12-03T15:30:00Z", "type": "Submitted", "actorId": "u-srojo", "projectId": "collections", "requestId": "PR-1037", "summary": "Submitted v1: Scale out Collections API (prod) · two other prod approvers required" },
    { "id": "ev-018", "at": "2026-12-03T16:00:00Z", "type": "ChangesRequested", "actorId": "u-srojo", "projectId": "logistics", "requestId": "PR-1046", "summary": "Changes requested on v1: use Consumption for the sync Function" },
    { "id": "ev-019", "at": "2026-12-03T17:10:00Z", "type": "VersionCreated", "actorId": "u-mrios", "projectId": "logistics", "requestId": "PR-1046", "summary": "v2 created by the assistant: Function on Consumption" },
    { "id": "ev-020", "at": "2026-12-03T17:12:00Z", "type": "Submitted", "actorId": "u-mrios", "projectId": "logistics", "requestId": "PR-1046", "summary": "Resubmitted v2" },
    { "id": "ev-021", "at": "2026-12-04T08:50:00Z", "type": "Approved", "actorId": "u-srojo", "projectId": "logistics", "requestId": "PR-1046", "summary": "Approved v2 · manual mode" },
    { "id": "ev-022", "at": "2026-12-04T08:58:00Z", "type": "Submitted", "actorId": "u-dperez", "projectId": "reporting", "requestId": "PR-1039", "summary": "Submitted v1: New Storage account for Reporting exports (dev)" },
    { "id": "ev-023", "at": "2026-12-04T09:15:00Z", "type": "AccessRequested", "actorId": "u-dperez", "projectId": "customers", "accessId": "AR-208", "summary": "Requested Contributor on rg-customers-test for 8 h" }
  ],

  "blueprints": {
    "testMatchDev": {
      "type": "InfraChange", "projectId": "billing", "sourceEnvironmentId": "billing-dev", "targetEnvironmentId": "billing-test",
      "title": "Make test match dev — Billing", "template": "billing-test.bicep",
      "defaultParams": { "aspSku": "P1v3", "sqlSku": "S2", "funcPlan": "EP1", "expires": "2027-06-30", "owner": "m.rios", "storagePublicAccess": "true" },
      "editableParams": [
        { "key": "aspSku", "label": "App Service plan SKU", "options": [ "B2", "P1v3", "P2v3" ] },
        { "key": "sqlSku", "label": "Azure SQL SKU", "options": [ "S0", "S1", "S2", "S3" ] },
        { "key": "funcPlan", "label": "Function plan", "options": [ "Consumption", "EP1" ] },
        { "key": "expires", "label": "Expires (tag)", "input": "date" },
        { "key": "owner", "label": "Owner (tag)", "input": "text" }
      ],
      "initial": "v1", "next": { "v1": "v2", "v2": "v2" },
      "comparison": [
        { "resource": "App Services", "source": "4 · on P1v3 × 2", "target": "2 · on B2 × 2" },
        { "resource": "Function App", "source": "func-billing-close-dev · EP1", "target": "missing" },
        { "resource": "Azure SQL", "source": "sqldb-billing · S2", "target": "sqldb-billing · S0" },
        { "resource": "Key Vault", "source": "kv-billing-dev", "target": "kv-billing-test" },
        { "resource": "Storage", "source": "stbillingdev · public blob on", "target": "stbillingtest · public blob off" },
        { "resource": "App Insights", "source": "appi-billing-dev", "target": "appi-billing-test" }
      ],
      "variants": {
        "v1": {
          "reason": "Initial proposal",
          "whatIf": [
            { "resource": "app-billing-notif-test", "type": "App Service", "change": "Create", "detail": "Same as dev · managed identity · Key Vault references" },
            { "resource": "app-billing-pdf-test", "type": "App Service", "change": "Create", "detail": "Same as dev · managed identity · Key Vault references" },
            { "resource": "func-billing-close-test", "type": "Function App", "change": "Create", "detail": "Plan {{funcPlan}} · managed identity" },
            { "resource": "asp-billing-test", "type": "App Service plan", "change": "Modify", "detail": "SKU B2 → {{aspSku}} (apps restart ~1 min)" },
            { "resource": "sql-billing-test/sqldb-billing", "type": "Azure SQL database", "change": "Modify", "detail": "SKU S0 → {{sqlSku}} · no data loss" },
            { "resource": "kv-billing-test", "type": "Key Vault", "change": "Modify", "detail": "4 new secrets generated for test (not copied) · Key Vault Secrets User for the 3 new identities" },
            { "resource": "stbillingtest", "type": "Storage account", "change": "Modify", "detail": "2 containers · allowBlobPublicAccess false → {{storagePublicAccess}}" },
            { "resource": "appi-billing-test", "type": "Application Insights", "change": "NoChange", "detail": "" }
          ],
          "steps": [
            { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." },
            { "command": "az deployment group what-if -g rg-billing-test --template-file billing-test.bicep --parameters @test.params.json", "explanation": "Shows what will be created or changed, without touching anything." },
            { "command": "az stack group create --name stack-billing-test -g rg-billing-test --template-file billing-test.bicep --parameters @test.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-billing-test) applies every change as a unit: plan B2 → {{aspSku}} (apps restart ~1 min), database S0 → {{sqlSku}} (no data lost), 2 App Services and 1 Function with managed identities, Key Vault Secrets User, Key Vault references and private endpoints, and storage with storagePublicAccess = {{storagePublicAccess}}, copied from dev (see the reviewer's finding).", "tone": "warn" },
            { "command": "az deployment group what-if -g rg-billing-test --template-file billing-test.bicep --parameters @test.params.json", "explanation": "Verification: should come back empty (test now matches dev)." }
          ],
          "reviewer": { "level": "yellow", "summary": "Review before approving · 2 warnings", "findings": [
            { "level": "warn", "title": "Storage would allow public blob access (storagePublicAccess = {{storagePublicAccess}})", "detail": "Copied from dev. Azure Policy 'Storage accounts should disable public blob access' will deny it, and the whole deployment fails with it. Suggest setting the parameter storagePublicAccess to false." },
            { "level": "warn", "title": "Cost goes up in test", "detail": "P1v3 and the Premium EP1 Function plan add most of it. See the cost card." },
            { "level": "ok", "title": "Tags complete", "detail": "owner, cost-center and expires on all 3 new resources." },
            { "level": "ok", "title": "Nothing is deleted", "detail": "What-if shows no deletions or replacements." },
            { "level": "ok", "title": "Secrets by reference", "detail": "New secrets for test; nothing copied from dev or prod." }
          ] },
          "policy": [
            { "rule": "Allowed locations", "result": "Pass", "detail": "East US 2" },
            { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center, expires" },
            { "rule": "Public blob access disabled", "result": "Block", "detail": "Parameter storagePublicAccess = {{storagePublicAccess}}" },
            { "rule": "Allowed App Service plan SKUs", "result": "Pass", "detail": "{{aspSku}}" },
            { "rule": "SQL Entra-only authentication", "result": "Pass", "detail": "" }
          ]
        },
        "v2": {
          "reason": "Approver asked to keep public blob access disabled (storagePublicAccess = false)",
          "paramsPatch": { "storagePublicAccess": "false" },
          "whatIf": [
            { "resource": "app-billing-notif-test", "type": "App Service", "change": "Create", "detail": "Same as dev · managed identity · Key Vault references" },
            { "resource": "app-billing-pdf-test", "type": "App Service", "change": "Create", "detail": "Same as dev · managed identity · Key Vault references" },
            { "resource": "func-billing-close-test", "type": "Function App", "change": "Create", "detail": "Plan {{funcPlan}} · managed identity" },
            { "resource": "asp-billing-test", "type": "App Service plan", "change": "Modify", "detail": "SKU B2 → {{aspSku}} (apps restart ~1 min)" },
            { "resource": "sql-billing-test/sqldb-billing", "type": "Azure SQL database", "change": "Modify", "detail": "SKU S0 → {{sqlSku}} · no data loss" },
            { "resource": "kv-billing-test", "type": "Key Vault", "change": "Modify", "detail": "4 new secrets generated for test (not copied) · Key Vault Secrets User for the 3 new identities" },
            { "resource": "stbillingtest", "type": "Storage account", "change": "Modify", "detail": "2 containers · public blob access stays off" },
            { "resource": "appi-billing-test", "type": "Application Insights", "change": "NoChange", "detail": "" }
          ],
          "steps": [
            { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." },
            { "command": "az deployment group what-if -g rg-billing-test --template-file billing-test.bicep --parameters @test.params.json", "explanation": "Shows what will be created or changed, without touching anything." },
            { "command": "az stack group create --name stack-billing-test -g rg-billing-test --template-file billing-test.bicep --parameters @test.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-billing-test) applies every change as a unit: plan B2 → {{aspSku}} (apps restart ~1 min), database S0 → {{sqlSku}} (no data lost), 2 App Services and 1 Function with managed identities, Key Vault Secrets User, Key Vault references and private endpoints. storagePublicAccess = false keeps public blob access off." },
            { "command": "az deployment group what-if -g rg-billing-test --template-file billing-test.bicep --parameters @test.params.json", "explanation": "Verification: should come back empty (test now matches dev)." }
          ],
          "reviewer": { "level": "green", "summary": "No blocking risks", "findings": [
            { "level": "ok", "title": "Public blob access stays off", "detail": "storagePublicAccess changed from true to false as the approver asked; Azure Policy passes." },
            { "level": "ok", "title": "Tags complete", "detail": "owner, cost-center and expires on all 3 new resources." },
            { "level": "ok", "title": "Nothing is deleted", "detail": "What-if shows no deletions or replacements." },
            { "level": "ok", "title": "Secrets by reference", "detail": "New secrets for test; nothing copied from dev or prod." },
            { "level": "info", "title": "Cost noted", "detail": "Within budget; see the cost card." }
          ] },
          "policy": [
            { "rule": "Allowed locations", "result": "Pass", "detail": "East US 2" },
            { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center, expires" },
            { "rule": "Public blob access disabled", "result": "Pass", "detail": "" },
            { "rule": "Allowed App Service plan SKUs", "result": "Pass", "detail": "{{aspSku}}" },
            { "rule": "SQL Entra-only authentication", "result": "Pass", "detail": "" }
          ]
        }
      },
      "cost": { "currentMonthly": 351, "fixed": 116, "fixedLabel": "Storage, Key Vault, App Insights, private endpoints",
        "components": [ { "label": "App Service plan × 2", "param": "aspSku", "table": "appServicePlan", "multiplier": 2 }, { "label": "Azure SQL", "param": "sqlSku", "table": "sqlDatabase" }, { "label": "Function plan", "param": "funcPlan", "table": "functionPlan" } ] },
      "clonePlan": [
        { "kind": "secrets", "text": "New secrets are generated for test and stored in kv-billing-test. Connection strings are never copied from dev, and never from prod." },
        { "kind": "identity", "text": "New managed identities for app-billing-notif-test, app-billing-pdf-test and func-billing-close-test, each with Key Vault Secrets User on kv-billing-test." },
        { "kind": "network", "text": "Private endpoints for sql-billing-test and kv-billing-test in vnet-nonprod / snet-billing-test, as in dev." },
        { "kind": "sql", "text": "Azure SQL keeps Entra-only authentication; apps connect with their managed identities." },
        { "kind": "data", "text": "Infrastructure and configuration only. No data is copied; loading test data is a separate process." }
      ],
      "bicep": [
        "// billing-test.bicep · generated by the assistant agent from rg-billing-dev",
        "targetScope = 'resourceGroup'",
        "",
        "param location string = 'eastus2'",
        "param env string = 'test'",
        "param aspSku string = '{{aspSku}}'",
        "param sqlSku string = '{{sqlSku}}'",
        "param funcPlan string = '{{funcPlan}}'",
        "param storagePublicAccess bool = {{storagePublicAccess}}",
        "param tags object = {",
        "  owner: '{{owner}}'",
        "  'cost-center': 'CC-210'",
        "  expires: '{{expires}}'",
        "  environment: env",
        "}",
        "",
        "// Built-in role: Key Vault Secrets User (read secrets only)",
        "var kvSecretsUser = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '4633458b-17de-408a-b874-0445c86b69e6')",
        "",
        "resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {",
        "  name: 'asp-billing-${env}'",
        "  location: location",
        "  kind: 'linux'",
        "  sku: { name: aspSku, capacity: 2 }   // B2 → aspSku: apps restart ~1 min",
        "  properties: { reserved: true }",
        "  tags: tags",
        "}",
        "",
        "resource kv 'Microsoft.KeyVault/vaults@2023-07-01' existing = {",
        "  name: 'kv-billing-${env}'",
        "}",
        "",
        "module apps 'modules/app-service.bicep' = [for app in ['notif', 'pdf']: {",
        "  name: 'app-${app}'",
        "  params: {",
        "    name: 'app-billing-${app}-${env}'",
        "    planId: plan.id",
        "    identity: 'SystemAssigned'",
        "    keyVaultName: kv.name            // settings use @Microsoft.KeyVault(...) references",
        "    appInsightsName: 'appi-billing-${env}'",
        "    privateEndpointSubnet: 'snet-billing-${env}'",
        "    tags: tags",
        "  }",
        "}]",
        "",
        "module closeFn 'modules/function.bicep' = {",
        "  name: 'func-close'",
        "  params: {",
        "    name: 'func-billing-close-${env}'",
        "    plan: funcPlan",
        "    identity: 'SystemAssigned'",
        "    keyVaultName: kv.name",
        "    tags: tags",
        "  }",
        "}",
        "",
        "// Role assignments are part of the deployment (no separate az role assignment)",
        "resource appSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for (app, i) in ['notif', 'pdf']: {",
        "  name: guid(kv.id, 'app-billing-${app}-${env}', 'kv-secrets-user')",
        "  scope: kv",
        "  properties: { roleDefinitionId: kvSecretsUser, principalId: apps[i].outputs.principalId, principalType: 'ServicePrincipal' }",
        "}]",
        "",
        "resource fnSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {",
        "  name: guid(kv.id, 'func-billing-close-${env}', 'kv-secrets-user')",
        "  scope: kv",
        "  properties: { roleDefinitionId: kvSecretsUser, principalId: closeFn.outputs.principalId, principalType: 'ServicePrincipal' }",
        "}",
        "",
        "resource db 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {",
        "  name: 'sql-billing-${env}/sqldb-billing'",
        "  location: location",
        "  sku: { name: sqlSku }                // S0 → sqlSku: scales in place, no data loss",
        "  tags: tags",
        "}",
        "",
        "resource st 'Microsoft.Storage/storageAccounts@2023-05-01' = {",
        "  name: 'stbilling${env}'",
        "  location: location",
        "  kind: 'StorageV2'",
        "  sku: { name: 'Standard_LRS' }",
        "  properties: {",
        "    allowBlobPublicAccess: storagePublicAccess",
        "    minimumTlsVersion: 'TLS1_2'",
        "  }",
        "  tags: tags",
        "}",
        "",
        "// test.params.json for this version: aspSku={{aspSku}}, sqlSku={{sqlSku}}, funcPlan={{funcPlan}}, storagePublicAccess={{storagePublicAccess}}"
      ],
      "qa": [
        { "q": "Does step 3 cause downtime in test?", "match": [ "downtime", "restart", "step 3", "outage" ], "a": "Yes. Step 3 is the single deployment, and the plan SKU change inside it restarts the 2 existing apps in test for about a minute. Test has no external users, but you could still schedule it after hours." },
        { "q": "Why is public blob access a problem?", "match": [ "public", "blob", "storagepublicaccess", "parameter", "storage" ], "a": "Dev allows anonymous read on blob containers, and the template copies it with storagePublicAccess = true. In test that would expose generated invoice PDFs. Azure Policy denies it anyway, and because everything is one deployment, the whole deployment would fail. I'd ask the requester to set storagePublicAccess to false (keep it off)." },
        { "q": "Is anything copied from prod?", "match": [ "prod", "copied", "copy", "secret", "connection string" ], "a": "No. Test gets its own secrets in kv-billing-test and its own managed identities. No connection strings are copied from dev or prod, and no data is copied." },
        { "q": "Can we use a cheaper Function plan?", "match": [ "cheaper", "consumption", "function plan", "cost", "ep1" ], "a": "Consumption saves about USD 160/mo, but it can't use VNet integration, so the Function couldn't reach SQL through the private endpoint. I'd keep EP1 for parity with dev." }
      ]
    },

    "prodMatchTest": {
      "type": "InfraChange", "projectId": "customers", "sourceEnvironmentId": "customers-test", "targetEnvironmentId": "customers-prod",
      "title": "Make prod match test — Customers", "template": "customers-prod.bicep",
      "defaultParams": { "includeDatabase": "yes", "aspSku": "P2v3" },
      "editableParams": [
        { "key": "includeDatabase", "label": "Include database (replace)", "options": [ "yes", "no" ] },
        { "key": "aspSku", "label": "App Service plan SKU", "options": [ "P1v3", "P2v3" ] }
      ],
      "initial": { "param": "includeDatabase", "map": { "yes": "full", "no": "noDb" } }, "next": { "full": "noDb", "noDb": "noDb" },
      "comparison": [
        { "resource": "App Service plan", "source": "P2v3 × 3", "target": "P1v3 × 3" },
        { "resource": "Azure SQL", "source": "collation UTF-8", "target": "collation CP1 (legacy)" },
        { "resource": "SQL firewall", "source": "no extra rules", "target": "AllowOfficeVPN" },
        { "resource": "App settings", "source": "2 newer non-secret settings", "target": "older values" },
        { "resource": "Key Vault", "source": "kv-customers-test", "target": "kv-customers-prod (lock)" }
      ],
      "variants": {
        "full": {
          "reason": "Initial proposal (includes the database)",
          "whatIf": [
            { "resource": "asp-customers-prod", "type": "App Service plan", "change": "Modify", "detail": "SKU P1v3 → {{aspSku}} (3 instances; apps restart one by one)" },
            { "resource": "sql-customers-prod/sqldb-customers", "type": "Azure SQL database", "change": "Replace", "detail": "Platform rule: collation can't change in place. ARM would fail the deployment; recreating the database loses all data." },
            { "resource": "sql-customers-prod/firewallRules/AllowOfficeVPN", "type": "SQL firewall rule", "change": "Delete", "detail": "Not in test and not managed by the stack: deleted by a separate out-of-band step" },
            { "resource": "app-customers-api-prod", "type": "App Service", "change": "Modify", "detail": "2 non-secret app settings aligned with test" },
            { "resource": "kv-customers-prod", "type": "Key Vault", "change": "NoChange", "detail": "Lock CanNotDelete kept" },
            { "resource": "appi-customers-prod", "type": "Application Insights", "change": "NoChange", "detail": "" }
          ],
          "steps": [
            { "command": "az account set --subscription sub-contoso-prod", "explanation": "Switches to the production subscription." },
            { "command": "az deployment group what-if -g rg-customers-prod --template-file customers-prod.bicep --parameters @prod.params.json", "explanation": "Preview only; changes nothing." },
            { "command": "az lock delete --name lock-sqldb-customers -g rg-customers-prod --namespace Microsoft.Sql --parent servers/sql-customers-prod --resource-type databases --resource sqldb-customers", "explanation": "Removes the CanNotDelete lock on the production database. The template puts the lock back.", "tone": "danger", "outOfBand": true },
            { "command": "az lock delete --name lock-rg-customers-prod -g rg-customers-prod", "explanation": "Removes the resource group lock, which is inherited and also blocks deletes. Step 7 restores it.", "tone": "danger", "outOfBand": true },
            { "command": "az sql server firewall-rule delete -g rg-customers-prod -s sql-customers-prod -n AllowOfficeVPN", "explanation": "The rule was created by hand and the stack does not manage it, so no deployment can delete it.", "tone": "danger", "outOfBand": true },
            { "command": "az stack group create --name stack-customers-prod -g rg-customers-prod --template-file customers-prod.bicep --parameters @prod.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-customers-prod): plan SKU P1v3 → {{aspSku}} (apps restart one instance at a time), 2 app settings and the new database collation. Azure can't change collation in place, so this step would fail; getting there means deleting the database and losing its data.", "tone": "danger" },
            { "command": "az lock create --name lock-rg-customers-prod -g rg-customers-prod --lock-type CanNotDelete", "explanation": "Restores the resource group lock removed in step 4. Run it even if the deployment fails; the database inherits it.", "tone": "warn", "outOfBand": true },
            { "command": "az deployment group what-if -g rg-customers-prod --template-file customers-prod.bicep --parameters @prod.params.json", "explanation": "Verification: should come back empty." }
          ],
          "reviewer": { "level": "red", "summary": "Do not approve as is · 3 high risks", "findings": [
            { "level": "danger", "title": "Production database would have to be replaced", "detail": "Collation can't change in place. The platform flags this as Replace (ARM what-if only shows a change): the deployment would fail, and recreating the database loses all customer data. Schema and data changes belong in a migration." },
            { "level": "danger", "title": "Removes resource locks in prod (steps 3 and 4)", "detail": "The locks exist to prevent exactly this kind of deletion. These steps run outside the deployment: if the run stops before step 7 restores the group lock, the resources stay unlocked." },
            { "level": "danger", "title": "Deletes firewall rule AllowOfficeVPN (step 5)", "detail": "An out-of-band delete of a hand-made rule: no rollback covers it. Support staff connect through this rule; test doesn't have it because test has no office access." },
            { "level": "warn", "title": "Over the project budget", "detail": "P2v3 × 3 adds about USD 876/mo. See the cost card." },
            { "level": "ok", "title": "Secrets stay in prod's Key Vault", "detail": "Nothing is copied from test into prod." }
          ] },
          "policy": [
            { "rule": "Allowed locations", "result": "Pass", "detail": "East US 2" },
            { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center" },
            { "rule": "Production change", "result": "Warn", "detail": "Needs the DevOps approver and a second approver" },
            { "rule": "Resource lock removal", "result": "Warn", "detail": "Steps 3 and 4 deal with the database and resource group locks" }
          ],
          "cost": { "currentMonthly": 1610, "components": [ { "label": "App Service plan × 3", "param": "aspSku", "table": "appServicePlan", "multiplier": 3 } ], "fixed": 734, "fixedLabel": "SQL, Key Vault, App Insights, private endpoints" }
        },
        "noDb": {
          "reason": "Database excluded after rejection (data changes go through a migration)",
          "paramsPatch": { "includeDatabase": "no" },
          "whatIf": [
            { "resource": "asp-customers-prod", "type": "App Service plan", "change": "Modify", "detail": "SKU P1v3 → {{aspSku}} (3 instances; apps restart one by one)" },
            { "resource": "app-customers-api-prod", "type": "App Service", "change": "Modify", "detail": "2 non-secret app settings aligned with test" },
            { "resource": "sql-customers-prod/sqldb-customers", "type": "Azure SQL database", "change": "NoChange", "detail": "Excluded from this request · lock kept" },
            { "resource": "kv-customers-prod", "type": "Key Vault", "change": "NoChange", "detail": "Lock CanNotDelete kept" },
            { "resource": "appi-customers-prod", "type": "Application Insights", "change": "NoChange", "detail": "" }
          ],
          "steps": [
            { "command": "az account set --subscription sub-contoso-prod", "explanation": "Switches to the production subscription." },
            { "command": "az deployment group what-if -g rg-customers-prod --template-file customers-prod.bicep --parameters @prod.params.json", "explanation": "Preview only; changes nothing." },
            { "command": "az stack group create --name stack-customers-prod -g rg-customers-prod --template-file customers-prod.bicep --parameters @prod.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-customers-prod): plan SKU P1v3 → {{aspSku}} (apps restart one instance at a time; schedule outside business hours) and the 2 app settings. includeDatabase = no: the database, its lock and the firewall rule are not touched.", "tone": "warn" },
            { "command": "az deployment group what-if -g rg-customers-prod --template-file customers-prod.bicep --parameters @prod.params.json", "explanation": "Verification: should come back empty." }
          ],
          "reviewer": { "level": "yellow", "summary": "Review before approving · 2 warnings", "findings": [
            { "level": "warn", "title": "Over the project budget", "detail": "The plan change still pushes Customers over its monthly budget. Consider P1v3 with autoscale." },
            { "level": "warn", "title": "Restart in production", "detail": "The plan change in the deployment (step 3) restarts apps one instance at a time. Schedule it outside business hours." },
            { "level": "ok", "title": "No deletions or replacements", "detail": "The database, its lock and the firewall rule are untouched." },
            { "level": "ok", "title": "Secrets stay in prod's Key Vault", "detail": "Nothing is copied from test into prod." }
          ] },
          "policy": [
            { "rule": "Allowed locations", "result": "Pass", "detail": "East US 2" },
            { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center" },
            { "rule": "Production change", "result": "Warn", "detail": "Needs the DevOps approver and a second approver" }
          ],
          "cost": { "currentMonthly": 1610, "components": [ { "label": "App Service plan × 3", "param": "aspSku", "table": "appServicePlan", "multiplier": 3 } ], "fixed": 734, "fixedLabel": "SQL, Key Vault, App Insights, private endpoints" }
        }
      },
      "clonePlan": [
        { "kind": "secrets", "text": "Prod keeps its own secrets in kv-customers-prod. Test connection strings are never copied into prod (and prod's are never copied into test)." },
        { "kind": "identity", "text": "Managed identities and their role assignments in prod stay as they are; no new identities." },
        { "kind": "network", "text": "Private endpoints for SQL and Key Vault in vnet-prod stay as they are." },
        { "kind": "lock", "text": "rg-customers-prod has CanNotDelete locks on the resource group and on sqldb-customers. Locks are declared in the template, so every deployment keeps them; only removing one needs a separate, explained step." },
        { "kind": "data", "text": "Infrastructure and configuration only. Data is never copied between environments." }
      ],
      "bicep": [
        "// customers-prod.bicep · generated from rg-customers-test",
        "param aspSku string = '{{aspSku}}'",
        "param includeDatabase string = '{{includeDatabase}}'   // 'yes' | 'no'",
        "",
        "resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {",
        "  name: 'asp-customers-prod'",
        "  location: 'eastus2'",
        "  sku: { name: aspSku, capacity: 3 }",
        "  properties: { zoneRedundant: true }",
        "}",
        "",
        "// Azure replaces the whole app settings list on every write. The platform's merge module",
        "// keeps every other setting as it is at deploy time; no person or agent sees their values",
        "module apiSettings 'platform/appsettings-merge.bicep' = {",
        "  name: 'appsettings-merge'",
        "  params: {",
        "    appName: 'app-customers-api-prod'",
        "    managedSettings: { /* only the 2 settings aligned with test */ }",
        "    removeSettings: []",
        "  }",
        "}",
        "",
        "resource db 'Microsoft.Sql/servers/databases@2023-08-01-preview' = if (includeDatabase == 'yes') {",
        "  name: 'sql-customers-prod/sqldb-customers'",
        "  location: 'eastus2'",
        "  properties: {",
        "    collation: 'Latin1_General_100_CI_AS_SC_UTF8'   // differs from prod: forces REPLACE",
        "  }",
        "}",
        "",
        "// The lock is part of the template: the deployment re-creates it after the replace",
        "resource dbLock 'Microsoft.Authorization/locks@2020-05-01' = if (includeDatabase == 'yes') {",
        "  name: 'lock-sqldb-customers'",
        "  scope: db",
        "  properties: { level: 'CanNotDelete' }",
        "}"
      ],
      "qa": [
        { "q": "What exactly happens to the database?", "match": [ "database", "data", "replace", "sql" ], "a": "Azure can't change a database's collation in place. A deployment with the new collation fails; reaching it means deleting sqldb-customers and creating an empty one. Redeploying the last good template would not bring the data back: rollback covers infrastructure, never data. Point-in-time restore would, but with the old collation again. This should not run." },
        { "q": "Why does it need two approvals?", "match": [ "two", "approval", "backup", "second" ], "a": "It targets production. Prod changes always need two approvers who are not the requester. If Sebastián had requested it himself, Lucía Gómez and Nicolás Vega would both have to approve." },
        { "q": "What would a safe version look like?", "match": [ "safe", "instead", "alternative", "version" ], "a": "Set includeDatabase to no and deploy with the standard detachAll, so nothing missing from the template is deleted: the database, its lock and the firewall rule stay. Keep only the plan SKU and the 2 app settings. The collation change, if needed, goes through a data migration owned by the team." }
      ]
    },

    "addFunction": {
      "type": "InfraChange", "projectId": "billing", "sourceEnvironmentId": null, "targetEnvironmentId": "billing-dev",
      "title": "Add a Function to dev — Billing", "template": "billing-dev.bicep",
      "defaultParams": { "purpose": "reminders", "trigger": "Timer", "funcPlan": "Consumption" },
      "editableParams": [
        { "key": "purpose", "label": "Name suffix", "input": "text" },
        { "key": "trigger", "label": "Trigger", "options": [ "Timer", "Service Bus queue", "HTTP" ] },
        { "key": "funcPlan", "label": "Function plan", "options": [ "Consumption", "EP1" ] }
      ],
      "initial": "v1", "next": { "v1": "v1" },
      "comparison": [],
      "variants": {
        "v1": {
          "reason": "Initial proposal",
          "whatIf": [
            { "resource": "func-billing-{{purpose}}-dev", "type": "Function App", "change": "Create", "detail": "{{trigger}} trigger · plan {{funcPlan}} · system-assigned identity" },
            { "resource": "func-billing-{{purpose}}-dev → kv-billing-dev", "type": "Role assignment", "change": "Create", "detail": "Key Vault Secrets User" },
            { "resource": "func-billing-{{purpose}}-dev → stbillingdev", "type": "Role assignment", "change": "Create", "detail": "Storage Blob Data Owner (Functions host, identity-based)" },
            { "resource": "stbillingdev", "type": "Storage account", "change": "Modify", "detail": "Adds the host containers for the Function" },
            { "resource": "appi-billing-dev", "type": "Application Insights", "change": "NoChange", "detail": "Connected via connection string reference" }
          ],
          "steps": [
            { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." },
            { "command": "az deployment group what-if -g rg-billing-dev --template-file billing-dev.bicep --parameters @dev.params.json", "explanation": "Preview only." },
            { "command": "az stack group create --name stack-billing-dev -g rg-billing-dev --template-file billing-dev.bicep --parameters @dev.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-billing-dev): creates func-billing-{{purpose}}-dev ({{trigger}}, {{funcPlan}}) with its managed identity, Key Vault references and App Insights, plus its 2 role assignments: Key Vault Secrets User (read secrets only) and Storage Blob Data Owner for the host storage." },
            { "command": "az deployment group what-if -g rg-billing-dev --template-file billing-dev.bicep --parameters @dev.params.json", "explanation": "Verification: should come back empty." }
          ],
          "reviewer": { "level": "green", "summary": "No risks found", "findings": [
            { "level": "ok", "title": "Identity-based connections", "detail": "No storage keys or connection strings in app settings." },
            { "level": "ok", "title": "Least privilege", "detail": "Secrets User (read) on Key Vault, scoped to one vault." },
            { "level": "ok", "title": "Tags complete", "detail": "owner, cost-center, expires." }
          ] },
          "policy": [
            { "rule": "Allowed locations", "result": "Pass", "detail": "East US 2" },
            { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center, expires" },
            { "rule": "Send diagnostics to Log Analytics", "result": "Pass", "detail": "Added automatically" }
          ]
        }
      },
      "cost": { "currentMonthly": 690, "fixed": 690, "fixedLabel": "Current dev environment", "components": [ { "label": "New Function plan", "param": "funcPlan", "table": "functionPlan" } ] },
      "clonePlan": [
        { "kind": "identity", "text": "New system-assigned managed identity for the Function, with Key Vault Secrets User on kv-billing-dev only." },
        { "kind": "secrets", "text": "Settings use Key Vault references; no secrets in app settings or in the script." },
        { "kind": "network", "text": "Dev has no private endpoints for Functions; inbound HTTP (if chosen) is restricted to the corporate network." }
      ],
      "bicep": [
        "// billing-dev.bicep (new module)",
        "module fn 'modules/function.bicep' = {",
        "  name: 'func-{{purpose}}'",
        "  params: {",
        "    name: 'func-billing-{{purpose}}-dev'",
        "    plan: '{{funcPlan}}'",
        "    trigger: '{{trigger}}'",
        "    identity: 'SystemAssigned'",
        "    storageAccountName: 'stbillingdev'   // identity-based host storage",
        "    keyVaultName: 'kv-billing-dev'",
        "    appInsightsName: 'appi-billing-dev'",
        "    tags: { owner: 'm.rios', 'cost-center': 'CC-210', expires: '2027-12-31', environment: 'dev' }",
        "  }",
        "}",
        "",
        "resource kv 'Microsoft.KeyVault/vaults@2023-07-01' existing = { name: 'kv-billing-dev' }",
        "resource st 'Microsoft.Storage/storageAccounts@2023-05-01' existing = { name: 'stbillingdev' }",
        "",
        "// Role assignments are deployed with the Function, so they roll back with it",
        "resource fnSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {",
        "  name: guid(kv.id, 'func-billing-{{purpose}}-dev', 'kv-secrets-user')",
        "  scope: kv",
        "  properties: {",
        "    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '4633458b-17de-408a-b874-0445c86b69e6')   // Key Vault Secrets User",
        "    principalId: fn.outputs.principalId",
        "    principalType: 'ServicePrincipal'",
        "  }",
        "}",
        "",
        "resource fnHostStorage 'Microsoft.Authorization/roleAssignments@2022-04-01' = {",
        "  name: guid(st.id, 'func-billing-{{purpose}}-dev', 'blob-data-owner')",
        "  scope: st",
        "  properties: {",
        "    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'b7e6dc6d-f1e8-4753-8033-0f276bb0955b')   // Storage Blob Data Owner",
        "    principalId: fn.outputs.principalId",
        "    principalType: 'ServicePrincipal'",
        "  }",
        "}"
      ],
      "qa": [
        { "q": "Why a role assignment instead of a connection string?", "match": [ "role", "connection", "key", "identity" ], "a": "With a managed identity there is no secret to leak or rotate. The Function reads Key Vault with Secrets User, scoped to kv-billing-dev only. Both role assignments are in the template, so they are created, and rolled back, together with the Function." }
      ]
    },

    "logisticsTestMatchDev": {
      "type": "InfraChange", "projectId": "logistics", "sourceEnvironmentId": "logistics-dev", "targetEnvironmentId": "logistics-test",
      "title": "Make test match dev — Logistics", "template": "logistics-test.bicep",
      "defaultParams": { "funcPlan": "EP1" },
      "editableParams": [ { "key": "funcPlan", "label": "Function plan", "options": [ "Consumption", "EP1" ] } ],
      "initial": "v1", "next": { "v1": "v2", "v2": "v3", "v3": "v3" },
      "comparison": [],
      "variants": {
        "v1": {
          "reason": "Initial proposal",
          "createdAt": "2026-12-03T14:30:00Z",
          "whatIf": [
            { "resource": "id-logistics-api-test", "type": "Managed identity", "change": "Create", "detail": "For app-logistics-api-test" },
            { "resource": "asp-logistics-test", "type": "App Service plan", "change": "Modify", "detail": "SKU B1 → P1v3" },
            { "resource": "kv-logistics-test", "type": "Key Vault", "change": "Create", "detail": "RBAC · purge protection" },
            { "resource": "func-logistics-sync-test", "type": "Function App", "change": "Create", "detail": "Plan {{funcPlan}}" },
            { "resource": "app-logistics-api-test", "type": "App Service", "change": "Modify", "detail": "Inline settings → Key Vault references" }
          ],
          "steps": [
            { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." },
            { "command": "az deployment group what-if -g rg-logistics-test --template-file logistics-test.bicep --parameters @test.params.json", "explanation": "Preview only; changes nothing." },
            { "command": "az stack group create --name stack-logistics-test -g rg-logistics-test --template-file logistics-test.bicep --parameters @test.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-logistics-test): the API's managed identity, plan B1 → P1v3, the Key Vault, func-logistics-sync-test on {{funcPlan}}, Key Vault references and the Key Vault Secrets User role assignment." },
            { "command": "az deployment group what-if -g rg-logistics-test --template-file logistics-test.bicep --parameters @test.params.json", "explanation": "Verification: should come back empty." }
          ],
          "reviewer": { "level": "yellow", "summary": "1 warning", "findings": [ { "level": "warn", "title": "Premium plan in test", "detail": "EP1 costs about USD 160/mo more than Consumption." } ] },
          "policy": [ { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center, expires" } ],
          "cost": { "currentMonthly": 120, "newMonthly": 563 }
        },
        "v2": {
          "reason": "Approver asked for the Consumption plan",
          "createdAt": "2026-12-03T17:10:00Z",
          "paramsPatch": { "funcPlan": "Consumption" },
          "whatIf": [
            { "resource": "id-logistics-api-test", "type": "Managed identity", "change": "Create", "detail": "For app-logistics-api-test" },
            { "resource": "asp-logistics-test", "type": "App Service plan", "change": "Modify", "detail": "SKU B1 → P1v3" },
            { "resource": "kv-logistics-test", "type": "Key Vault", "change": "Create", "detail": "RBAC · purge protection" },
            { "resource": "func-logistics-sync-test", "type": "Function App", "change": "Create", "detail": "Plan {{funcPlan}} · Service Bus trigger" },
            { "resource": "app-logistics-api-test", "type": "App Service", "change": "Modify", "detail": "Inline settings → Key Vault references" },
            { "resource": "id-logistics-api-test → kv-logistics-test", "type": "Role assignment", "change": "Create", "detail": "Key Vault Secrets User" }
          ],
          "steps": [
            { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." },
            { "command": "az deployment group what-if -g rg-logistics-test --template-file logistics-test.bicep --parameters @test.params.json", "explanation": "Preview only; changes nothing. What-if can't see soft-deleted vaults, so it can't predict a name conflict." },
            { "command": "az stack group create --name stack-logistics-test -g rg-logistics-test --template-file logistics-test.bicep --parameters @test.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "One deployment (stack-logistics-test): the API's managed identity, plan B1 → P1v3, the Key Vault (RBAC, purge protection), func-logistics-sync-test on {{funcPlan}}, the API's Key Vault references and its Key Vault Secrets User role assignment." },
            { "command": "az deployment group what-if -g rg-logistics-test --template-file logistics-test.bicep --parameters @test.params.json", "explanation": "Verification: should come back empty." }
          ],
          "failure": {
            "step": 3, "code": "VaultAlreadyExists",
            "message": "(ConflictError) A vault with the same name already exists in deleted state. You need to either recover or purge the existing key vault. Vault name: kv-logistics-test.",
            "cause": "kv-logistics-test was soft-deleted on 2026-11-28 when PR-1035 retired the old test resources. Its name stays reserved for 90 days (scheduled purge 2027-02-26). The old vault had no purge protection, so it can be purged.",
            "note": "A deployment is one unit for approval and rollback, but Azure does not undo it on failure: resources that don't depend on the vault finished before the error and stay.",
            "created": [ "id-logistics-api-test · managed identity created", "asp-logistics-test · upgraded B1 → P1v3" ],
            "notCreated": [ "kv-logistics-test · VaultAlreadyExists", "func-logistics-sync-test · depends on the vault", "app-logistics-api-test · Key Vault references not applied", "Role assignment on the vault · depends on the vault" ],
            "verificationDiff": [
              { "resource": "kv-logistics-test", "type": "Key Vault", "change": "Create", "detail": "Missing: expected by the approved preview" },
              { "resource": "func-logistics-sync-test", "type": "Function App", "change": "Create", "detail": "Missing" },
              { "resource": "app-logistics-api-test", "type": "App Service", "change": "Modify", "detail": "2 settings still inline; Key Vault references not applied" },
              { "resource": "id-logistics-api-test → kv-logistics-test", "type": "Role assignment", "change": "Create", "detail": "Missing" }
            ]
          },
          "reviewer": { "level": "green", "summary": "No blocking risks", "findings": [
            { "level": "ok", "title": "Consumption plan", "detail": "Matches the approver's comment." },
            { "level": "ok", "title": "Settings move to Key Vault references", "detail": "Removes 2 inline secrets from the API's settings." },
            { "level": "ok", "title": "One deployment", "detail": "Identity, plan, vault, Function and role assignment are in the template; no separate az commands." },
            { "level": "info", "title": "Vault name was used before", "detail": "PR-1035 deleted a vault with this name on 2026-11-28. If it's still soft-deleted, the deployment (step 3) will fail." }
          ] },
          "policy": [
            { "rule": "Allowed locations", "result": "Pass", "detail": "Central US" },
            { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center, expires" },
            { "rule": "Key Vault soft delete and purge protection", "result": "Pass", "detail": "" }
          ],
          "cost": { "currentMonthly": 120, "newMonthly": 402 }
        },
        "v3": {
          "reason": "Fix after the deployment failed at step 3: purge the soft-deleted vault left by PR-1035, then deploy",
          "paramsPatch": { "funcPlan": "Consumption" },
          "whatIf": [
            { "resource": "id-logistics-api-test", "type": "Managed identity", "change": "NoChange", "detail": "Already created by the failed run" },
            { "resource": "asp-logistics-test", "type": "App Service plan", "change": "NoChange", "detail": "Already P1v3" },
            { "resource": "kv-logistics-test (deleted)", "type": "Key Vault (soft-deleted)", "change": "Delete", "detail": "Purged permanently by the out-of-band step before the deployment. Held only retired test secrets." },
            { "resource": "kv-logistics-test", "type": "Key Vault", "change": "Create", "detail": "RBAC · purge protection" },
            { "resource": "func-logistics-sync-test", "type": "Function App", "change": "Create", "detail": "Plan {{funcPlan}} · Service Bus trigger" },
            { "resource": "app-logistics-api-test", "type": "App Service", "change": "Modify", "detail": "Inline settings → Key Vault references" },
            { "resource": "id-logistics-api-test → kv-logistics-test", "type": "Role assignment", "change": "Create", "detail": "Key Vault Secrets User" }
          ],
          "steps": [
            { "command": "az account set --subscription sub-contoso-nonprod", "explanation": "Switches to the non-production subscription." },
            { "command": "az deployment group what-if -g rg-logistics-test --template-file logistics-test.bicep --parameters @test.params.json", "explanation": "Preview only. The identity and the plan already exist from the failed run, so they show no change." },
            { "command": "az keyvault purge --name kv-logistics-test --location centralus", "explanation": "Before the deployment: permanently deletes the soft-deleted vault retired by PR-1035 (check it first with az keyvault show-deleted). A deployment can't purge a deleted vault, and it can't create a vault while the name is reserved. Irreversible; it held only retired test secrets.", "tone": "warn", "outOfBand": true },
            { "command": "az stack group create --name stack-logistics-test -g rg-logistics-test --template-file logistics-test.bicep --parameters @test.params.json --action-on-unmanage detachAll --deny-settings-mode none --yes", "explanation": "The same single deployment as v2 (stack-logistics-test). Idempotent: the identity and the plan report no change; it creates the vault, func-logistics-sync-test on {{funcPlan}}, the Key Vault references and the role assignment." },
            { "command": "az deployment group what-if -g rg-logistics-test --template-file logistics-test.bicep --parameters @test.params.json", "explanation": "Verification: should come back empty." }
          ],
          "reviewer": { "level": "yellow", "summary": "Review before approving · 1 warning", "findings": [
            { "level": "warn", "title": "Purge is irreversible (step 3)", "detail": "Out-of-band and outside any rollback. The deleted vault held only secrets of the retired environment (PR-1035). Alternatives: rename to kv-logistics-test2 and let the old one expire on 2027-02-26, or recover it with createMode 'recover' in Bicep (brings the retired secrets back)." },
            { "level": "ok", "title": "Deployment is idempotent", "detail": "Same template as v2. What the failed run already applied (identity, plan) reports no change." },
            { "level": "info", "title": "Purge protection on the new vault", "detail": "Future deletes stay recoverable, but the vault can no longer be purged: if test is retired again, a re-create must recover the vault or use a new name for 90 days." }
          ] },
          "policy": [
            { "rule": "Allowed locations", "result": "Pass", "detail": "Central US" },
            { "rule": "Required tags", "result": "Pass", "detail": "owner, cost-center, expires" },
            { "rule": "Key Vault soft delete and purge protection", "result": "Pass", "detail": "" }
          ],
          "cost": { "currentMonthly": 412, "newMonthly": 402 }
        }
      },
      "cost": null,
      "clonePlan": [
        { "kind": "secrets", "text": "New secrets for test in kv-logistics-test. Nothing is copied from dev; prod values are never used." },
        { "kind": "identity", "text": "New managed identity id-logistics-api-test with Key Vault Secrets User on the test vault." },
        { "kind": "network", "text": "Logistics dev has no private endpoints; test matches dev (public endpoints restricted by IP rules)." },
        { "kind": "data", "text": "Infrastructure and configuration only. No data is copied." }
      ],
      "bicep": [
        "// logistics-test.bicep · generated from rg-logistics-dev",
        "param location string = 'centralus'",
        "param funcPlan string = '{{funcPlan}}'",
        "",
        "resource apiId 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {",
        "  name: 'id-logistics-api-test'",
        "  location: location",
        "}",
        "",
        "resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {",
        "  name: 'asp-logistics-test'",
        "  location: location",
        "  kind: 'linux'",
        "  sku: { name: 'P1v3', capacity: 1 }   // was B1",
        "  properties: { reserved: true }",
        "}",
        "",
        "resource kv 'Microsoft.KeyVault/vaults@2023-07-01' = {",
        "  name: 'kv-logistics-test'",
        "  location: location",
        "  properties: {",
        "    tenantId: subscription().tenantId",
        "    sku: { family: 'A', name: 'standard' }",
        "    enableRbacAuthorization: true",
        "    enablePurgeProtection: true",
        "  }",
        "}",
        "",
        "// Key Vault Secrets User for the API identity (no separate az role assignment)",
        "resource apiSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {",
        "  name: guid(kv.id, apiId.id, 'kv-secrets-user')",
        "  scope: kv",
        "  properties: {",
        "    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '4633458b-17de-408a-b874-0445c86b69e6')",
        "    principalId: apiId.properties.principalId",
        "    principalType: 'ServicePrincipal'",
        "  }",
        "}",
        "",
        "module api 'modules/app-service.bicep' = {",
        "  name: 'app-api'",
        "  params: { name: 'app-logistics-api-test', planId: plan.id, userAssignedIdentityId: apiId.id, keyVaultName: kv.name }   // settings → Key Vault references",
        "}",
        "",
        "module fn 'modules/function.bicep' = {",
        "  name: 'func-sync'",
        "  params: { name: 'func-logistics-sync-test', plan: funcPlan, trigger: 'Service Bus queue', keyVaultName: kv.name }",
        "}"
      ],
      "qa": [
        { "q": "Why did the deployment fail?", "match": [ "fail", "step 3", "conflict", "error" ], "a": "kv-logistics-test still exists in soft-deleted state from PR-1035 (2026-11-28). Key Vault names are global and stay reserved until the vault is purged or the retention ends on 2027-02-26. What-if can't see soft-deleted vaults, so the preview didn't catch it." },
        { "q": "Why is the purge outside the deployment?", "match": [ "outside", "out-of-band", "bicep", "template", "why not" ], "a": "Purging a soft-deleted vault is a data-plane action on a vault that no longer exists in the resource group; no template can express it. It has to happen before the deployment because the deployment can't create a vault while the name is reserved." },
        { "q": "Purge or rename?", "match": [ "purge", "rename", "alternative", "recover" ], "a": "Purging is irreversible but the vault held only secrets of the retired environment, so it's safe here. Renaming to kv-logistics-test2 avoids the purge but breaks the naming convention. Recovering it (createMode 'recover') brings back retired secrets. I'd purge." }
      ]
    }
  },

  "assistantFlows": {
    "test-match-dev": {
      "blueprint": "testMatchDev", "label": "Make test match dev", "hint": "Billing · dev → test",
      "keywords": [ "test", "match dev", "test like dev", "same as dev" ],
      "userOpening": "I want test for the Billing project to match dev.",
      "turns": [
        { "say": "Sure. I read <code>rg-billing-dev</code> and <code>rg-billing-test</code>. Test is missing 2 App Services and 1 Function, its App Service plan is on B2 (dev: P1v3) and its SQL database is on S0 (dev: S2). The comparison and the what-if preview are on the right.", "reveal": "whatIf" },
        { "say": "Should the test SQL database be the same size as dev? I kept <strong>S2</strong> so load tests are comparable. S1 saves about USD 45/mo.", "reveal": "params",
          "choices": [ { "label": "Keep S2", "set": { "sqlSku": "S2" }, "user": "Keep S2, same as dev." }, { "label": "Drop to S1", "set": { "sqlSku": "S1" }, "user": "Drop it to S1." } ] },
        { "say": "Cloning plan: test gets <strong>new secrets</strong> in its own Key Vault and <strong>new managed identities</strong>. I never copy connection strings from dev, and never from prod. Dev uses <strong>private endpoints</strong> for SQL and Key Vault, so I added them for test too.", "reveal": "clonePlan",
          "choices": [ { "label": "Sounds good", "user": "Sounds good." }, { "label": "Why new secrets?", "user": "Why not reuse dev's secrets?", "reply": "Sharing secrets between environments means a leak in test is a leak in dev, and rotation breaks both. Each environment gets its own." } ] },
        { "say": "Last thing: test needs an <code>expires</code> tag. I set <strong>2027-06-30</strong>. You can change any parameter with <em>Edit parameters</em>, look at the Bicep template, and submit when you're ready. The reviewer agent will analyze it and DevOps decides.", "reveal": "cost", "ready": true }
      ]
    },
    "prod-match-test": {
      "blueprint": "prodMatchTest", "label": "Make prod match test", "hint": "Customers · test → prod (destructive)",
      "keywords": [ "prod", "production" ],
      "userOpening": "Make prod match test for Customers.",
      "turns": [
        { "say": "I compared <code>rg-customers-test</code> with <code>rg-customers-prod</code> <span class=\"badge b-prod\">PROD</span>. Test's plan is P2v3 (raised in PR-1043), prod is on P1v3. The test database was created with a UTF-8 collation; prod uses the legacy one. Prod also has a firewall rule, AllowOfficeVPN, that test doesn't.", "reveal": "whatIf" },
        { "say": "<strong>Heads-up:</strong> collation can't change in place. To match test, the template has to <strong>replace the production database</strong>: it is deleted and recreated, and its data is lost. Cloning copies infrastructure, never data. Include the database anyway?", "reveal": "params",
          "choices": [ { "label": "Include it, match test exactly", "set": { "includeDatabase": "yes" }, "user": "Include it. Prod should match test exactly." }, { "label": "Exclude the database", "set": { "includeDatabase": "no" }, "user": "Exclude the database." } ] },
        { "say": "Prod keeps its own secrets in <code>kv-customers-prod</code>; I never copy test connection strings into prod. Private endpoints stay as they are. <code>rg-customers-prod</code> has <strong>CanNotDelete locks</strong>; if the database is included, the script has to remove the locks first (the database lock and the inherited resource group lock), and they are restored afterwards. The unmanaged firewall rule needs its own delete step.", "reveal": "clonePlan",
          "choices": [ { "label": "Understood", "user": "Understood." } ] },
        { "say": "Production changes need <strong>two approvals</strong>: Sebastián Rojo (DevOps) and a second production approver (Lucía Gómez or Nicolás Vega). Review the red items in the what-if before you submit.", "reveal": "cost", "ready": true }
      ]
    },
    "add-function": {
      "blueprint": "addFunction", "label": "Add a Function to dev", "hint": "Billing · dev",
      "keywords": [ "function", "func" ],
      "userOpening": "Add a Function to Billing dev.",
      "turns": [
        { "say": "What will the Function do? That decides the trigger.", "reveal": "whatIf",
          "choices": [ { "label": "Nightly reminders (timer)", "set": { "trigger": "Timer", "purpose": "reminders" }, "user": "Send payment reminders every night." }, { "label": "Process queue messages", "set": { "trigger": "Service Bus queue", "purpose": "events" }, "user": "Process invoice events from Service Bus." }, { "label": "Small HTTP API", "set": { "trigger": "HTTP", "purpose": "hooks" }, "user": "Receive webhooks over HTTP." } ] },
        { "say": "Hosting: <strong>Consumption</strong> is cheapest and fine for dev. <strong>Premium EP1</strong> avoids cold starts and supports VNet integration.", "reveal": "params",
          "choices": [ { "label": "Consumption", "set": { "funcPlan": "Consumption" }, "user": "Consumption." }, { "label": "Premium EP1", "set": { "funcPlan": "EP1" }, "user": "Premium EP1." } ] },
        { "say": "It gets its own <strong>managed identity</strong> with Key Vault Secrets User on <code>kv-billing-dev</code>, settings as Key Vault references, and it reports to <code>appi-billing-dev</code>. Ready to submit.", "reveal": "cost", "ready": true }
      ]
    }
  },

  "reviewerQa": [
    { "match": [ "rollback", "roll back", "undo", "fails", "failure" ], "a": "Every change is one deployment stack, so it is approved and rolled back as a unit. Azure doesn't undo a failed deployment by itself: what finished before the error stays. You can retry, fix it with a new version, or redeploy the last good template to the same stack; each option is a new approval. Data is never rolled back: backups, soft delete and locks protect it." },
    { "match": [ "out-of-band", "outside the deployment", "separate step", "exception" ], "a": "A step outside the deployment is only allowed when Azure requires it: purging a soft-deleted Key Vault, removing a lock that protects the resource being replaced, deleting something no template manages, or Azure DevOps objects. Those steps are marked and are not covered by a rollback." },
    { "match": [ "approve", "should i" ], "a": "I don't approve anything; I only explain risks. The decision is yours, and Azure Policy and budgets enforce the hard rules." },
    { "match": [ "policy" ], "a": "The Azure Policy check is deterministic: it's what Azure will enforce. My findings are explanations on top of it." }
  ],

  "goldenPath": {
    "defaults": { "name": "Payroll", "code": "payroll", "ownerId": "u-mrios", "costCenter": "CC-210 Finance", "region": "East US 2", "expires": "2027-06-30", "monthlyBudget": 900 },
    "regions": [ "East US 2", "Central US" ],
    "costCenters": [ "CC-120 Sales", "CC-210 Finance", "CC-330 Operations", "CC-410 Data" ],
    "naming": [
      { "type": "Resource group", "pattern": "rg-{code}-{env}" },
      { "type": "App Service plan", "pattern": "asp-{code}-{env}" },
      { "type": "App Service (API)", "pattern": "app-{code}-api-{env}" },
      { "type": "App Service (web)", "pattern": "app-{code}-web-{env}" },
      { "type": "Azure SQL server / database", "pattern": "sql-{code}-{env} / sqldb-{code}" },
      { "type": "Key Vault", "pattern": "kv-{code}-{env}" },
      { "type": "Application Insights", "pattern": "appi-{code}-{env}" },
      { "type": "Log Analytics workspace", "pattern": "log-{code}-{env}" },
      { "type": "Storage account", "pattern": "st{code}{env}" }
    ],
    "identities": [
      { "identity": "app-{code}-api-{env} (system-assigned)", "role": "Key Vault Secrets User", "scope": "kv-{code}-{env}" },
      { "identity": "app-{code}-api-{env} (system-assigned)", "role": "db_datareader + db_datawriter (Entra user in DB)", "scope": "sqldb-{code}" },
      { "identity": "app-{code}-web-{env} (system-assigned)", "role": "Key Vault Secrets User", "scope": "kv-{code}-{env}" },
      { "identity": "app-{code}-api-{env} (system-assigned)", "role": "Storage Blob Data Contributor", "scope": "st{code}{env}" },
      { "identity": "id-{code}-{env}-pipeline (federated, used by sc-{code}-{env})", "role": "Contributor", "scope": "rg-{code}-{env}" }
    ],
    "kvRefs": [
      { "setting": "ConnectionStrings__Sql", "value": "Server=sql-{code}-{env}.database.windows.net; Authentication=Active Directory Default; Database=sqldb-{code}", "note": "No password: managed identity" },
      { "setting": "ExternalApi__Key", "value": "@Microsoft.KeyVault(SecretUri=https://kv-{code}-{env}.vault.azure.net/secrets/external-api-key)", "note": "Key Vault reference" },
      { "setting": "APPLICATIONINSIGHTS_CONNECTION_STRING", "value": "@Microsoft.KeyVault(SecretUri=https://kv-{code}-{env}.vault.azure.net/secrets/appi-connection)", "note": "Key Vault reference" }
    ],
    "pipelines": [
      { "name": "{code}-infra", "purpose": "Deploys the Bicep template (what-if on PR, deploy on approval)" },
      { "name": "{code}-app", "purpose": "Builds and deploys the app. Owned by the team, not by this platform" }
    ],
    "monthlyCost": [ { "item": "App Service plan B2", "usd": 110 }, { "item": "Azure SQL S1", "usd": 30 }, { "item": "Key Vault", "usd": 4 }, { "item": "App Insights + Log Analytics", "usd": 62 }, { "item": "Storage", "usd": 18 } ]
  }
};
