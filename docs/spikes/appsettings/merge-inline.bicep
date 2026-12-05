// Variant 1: read-merge in one template (existing + deployed same config resource)
param appName string
@description('Settings the platform declares: allow-listed values and Key Vault references only')
param managedSettings object
@description('Names the approved request removes')
param removeSettings array = []

resource site 'Microsoft.Web/sites@2024-04-01' existing = {
  name: appName
}

resource current 'Microsoft.Web/sites/config@2024-04-01' existing = {
  parent: site
  name: 'appsettings'
}

var kept = toObject(filter(items(current.list().properties), x => !contains(removeSettings, x.key)), x => x.key, x => x.value)

resource appSettings 'Microsoft.Web/sites/config@2024-04-01' = {
  parent: site
  name: 'appsettings'
  properties: union(kept, managedSettings)
}
