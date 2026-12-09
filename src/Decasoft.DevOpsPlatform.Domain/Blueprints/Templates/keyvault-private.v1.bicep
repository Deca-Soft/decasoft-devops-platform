@minLength(3)
@maxLength(24)
param vaultName string

@maxLength(128)
param allowedAddresses array

@minLength(2)
@maxLength(32)
param projectKey string

@minLength(1)
@maxLength(64)
param environmentName string

@minValue(1)
param requestId int

resource vault 'Microsoft.KeyVault/vaults@2026-02-01' = {
  name: vaultName
  location: resourceGroup().location
  tags: {
    project: projectKey
    environment: environmentName
    createdBy: 'devopsapp'
    requestId: string(requestId)
  }
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    accessPolicies: []
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
    enablePurgeProtection: true
    enabledForDeployment: false
    enabledForTemplateDeployment: false
    enabledForDiskEncryption: false
    publicNetworkAccess: empty(allowedAddresses) ? 'Disabled' : 'Enabled'
    networkAcls: {
      defaultAction: 'Deny'
      bypass: 'None'
      ipRules: [
        for address in allowedAddresses: {
          value: address
        }
      ]
      virtualNetworkRules: []
    }
  }
}
