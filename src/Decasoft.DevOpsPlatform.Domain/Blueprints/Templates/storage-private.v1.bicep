@minLength(3)
@maxLength(24)
param accountName string

@allowed([
  'Standard_LRS'
  'Standard_ZRS'
])
param sku string

@minLength(2)
@maxLength(32)
param projectKey string

@minLength(1)
@maxLength(64)
param environmentName string

@minValue(1)
param requestId int

resource account 'Microsoft.Storage/storageAccounts@2025-06-01' = {
  name: accountName
  location: resourceGroup().location
  kind: 'StorageV2'
  sku: {
    name: sku
  }
  tags: {
    project: projectKey
    environment: environmentName
    createdBy: 'devopsapp'
    requestId: string(requestId)
  }
  properties: {
    publicNetworkAccess: 'Disabled'
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    defaultToOAuthAuthentication: true
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    allowCrossTenantReplication: false
    networkAcls: {
      defaultAction: 'Deny'
      bypass: 'None'
      ipRules: []
      virtualNetworkRules: []
    }
  }
}
