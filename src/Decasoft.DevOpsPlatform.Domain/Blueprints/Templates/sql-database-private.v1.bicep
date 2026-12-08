@minLength(1)
@maxLength(63)
param serverName string

@minLength(1)
@maxLength(128)
param databaseName string

@minLength(36)
@maxLength(36)
param adminGroupObjectId string

@minLength(1)
@maxLength(128)
param adminGroupName string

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

var tags = {
  project: projectKey
  environment: environmentName
  createdBy: 'devopsapp'
  requestId: string(requestId)
}

resource server 'Microsoft.Sql/servers@2025-01-01' = {
  name: serverName
  location: resourceGroup().location
  tags: tags
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    version: '12.0'
    minimalTlsVersion: '1.2'
    publicNetworkAccess: empty(allowedAddresses) ? 'Disabled' : 'Enabled'
    administrators: {
      administratorType: 'ActiveDirectory'
      principalType: 'Group'
      login: adminGroupName
      sid: adminGroupObjectId
      tenantId: subscription().tenantId
      azureADOnlyAuthentication: true
    }
  }
}

resource database 'Microsoft.Sql/servers/databases@2025-01-01' = {
  parent: server
  name: databaseName
  location: resourceGroup().location
  tags: tags
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: 2
  }
  properties: {
    useFreeLimit: true
    freeLimitExhaustionBehavior: 'AutoPause'
    maxSizeBytes: 34359738368
    requestedBackupStorageRedundancy: 'Local'
    zoneRedundant: false
  }
}

@batchSize(1)
resource firewallRules 'Microsoft.Sql/servers/firewallRules@2025-01-01' = [
  for address in allowedAddresses: {
    parent: server
    name: 'allow-${replace(address, '.', '-')}'
    properties: {
      startIpAddress: address
      endIpAddress: address
    }
  }
]
