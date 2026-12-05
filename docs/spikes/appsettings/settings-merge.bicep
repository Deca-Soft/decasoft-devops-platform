// Module: receives the current settings as a secure object and writes the merged list
param appName string
@secure()
param currentSettings object
param managedSettings object
param removeSettings array = []

resource site 'Microsoft.Web/sites@2024-04-01' existing = {
  name: appName
}

var kept = toObject(filter(items(currentSettings), x => !contains(removeSettings, x.key)), x => x.key, x => x.value)

resource appSettings 'Microsoft.Web/sites/config@2024-04-01' = {
  parent: site
  name: 'appsettings'
  properties: union(kept, managedSettings)
}
