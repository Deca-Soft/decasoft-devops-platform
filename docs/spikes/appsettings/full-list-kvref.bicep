// Variant 3: full list declared; every secret is a Key Vault reference (no secret values anywhere)
param appName string
param kvName string
param featureNewInvoiceEngine string
param pdfEndpoint string

resource site 'Microsoft.Web/sites@2024-04-01' existing = {
  name: appName
}

resource appSettings 'Microsoft.Web/sites/config@2024-04-01' = {
  parent: site
  name: 'appsettings'
  properties: {
    Features__NewInvoiceEngine: featureNewInvoiceEngine
    Pdf__Endpoint: pdfEndpoint
    ExternalApi__Key: '@Microsoft.KeyVault(VaultName=${kvName};SecretName=external-api-key)'
  }
}

resource slotNames 'Microsoft.Web/sites/config@2024-04-01' = {
  parent: site
  name: 'slotConfigNames'
  properties: {
    appSettingNames: [ 'ExternalApi__Key' ]
  }
}
