@minLength(2)
@maxLength(60)
param appName string

@minLength(1)
@maxLength(60)
param planName string

@allowed([
  'F1'
])
param sku string

@maxLength(128)
param allowedAddresses array

@minLength(131)
@maxLength(345)
param webIdentityResourceId string

@minLength(36)
@maxLength(36)
param webIdentityClientId string

@minLength(131)
@maxLength(345)
param previewIdentityResourceId string

@minLength(36)
@maxLength(36)
param previewIdentityClientId string

@minLength(36)
@maxLength(36)
param signInClientId string

@minLength(36)
@maxLength(36)
param entraServicePrincipalId string

@minLength(1)
@maxLength(63)
param sqlServerName string

@minLength(1)
@maxLength(128)
param sqlDatabaseName string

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

var allowRules = [
  for (address, index) in allowedAddresses: {
    name: 'allow-${replace(address, '.', '-')}'
    action: 'Allow'
    priority: 100 + index
    ipAddress: '${address}/32'
    tag: 'Default'
  }
]

resource plan 'Microsoft.Web/serverfarms@2025-03-01' = {
  name: planName
  location: resourceGroup().location
  kind: 'linux'
  sku: {
    name: sku
    capacity: 1
  }
  tags: tags
  properties: {
    reserved: true
  }
}

resource site 'Microsoft.Web/sites@2025-03-01' = {
  name: appName
  location: resourceGroup().location
  kind: 'app,linux'
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${webIdentityResourceId}': {}
      '${previewIdentityResourceId}': {}
    }
  }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    publicNetworkAccess: empty(allowedAddresses) ? 'Disabled' : 'Enabled'
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      alwaysOn: false
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      scmMinTlsVersion: '1.2'
      webSocketsEnabled: true
      ipSecurityRestrictionsDefaultAction: 'Deny'
      ipSecurityRestrictions: allowRules
      scmIpSecurityRestrictionsDefaultAction: 'Deny'
      scmIpSecurityRestrictionsUseMain: false
      scmIpSecurityRestrictions: allowRules
      appSettings: [
        {
          name: 'AzureAd__Instance'
          value: environment().authentication.loginEndpoint
        }
        {
          name: 'AzureAd__TenantId'
          value: subscription().tenantId
        }
        {
          name: 'AzureAd__ClientId'
          value: signInClientId
        }
        {
          name: 'AzureAd__ClientCredentials__0__SourceType'
          value: 'SignedAssertionFromManagedIdentity'
        }
        {
          name: 'AzureAd__ClientCredentials__0__ManagedIdentityClientId'
          value: webIdentityClientId
        }
        {
          name: 'EntraCheck__ServicePrincipalId'
          value: entraServicePrincipalId
        }
        {
          name: 'Azure__Credential'
          value: 'ManagedIdentity'
        }
        {
          name: 'Azure__TenantId'
          value: subscription().tenantId
        }
        {
          name: 'Azure__ClientId'
          value: webIdentityClientId
        }
        {
          name: 'Azure__Preview__Credential'
          value: 'ManagedIdentity'
        }
        {
          name: 'Azure__Preview__ClientId'
          value: previewIdentityClientId
        }
        {
          name: 'ConnectionStrings__platformdb'
          value: 'Server=tcp:${sqlServerName}${environment().suffixes.sqlServerHostname},1433;Database=${sqlDatabaseName};Authentication=Active Directory Managed Identity;User Id=${webIdentityClientId};Encrypt=True;TrustServerCertificate=False;Connection Timeout=30'
        }
        {
          name: 'CircuitHub__AllowedOrigins__0'
          value: 'https://${appName}.azurewebsites.net'
        }
        {
          name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED'
          value: 'true'
        }
      ]
    }
  }
}

resource ftpCredentials 'Microsoft.Web/sites/basicPublishingCredentialsPolicies@2025-03-01' = {
  parent: site
  name: 'ftp'
  properties: {
    allow: false
  }
}

resource scmCredentials 'Microsoft.Web/sites/basicPublishingCredentialsPolicies@2025-03-01' = {
  parent: site
  name: 'scm'
  properties: {
    allow: false
  }
}
