// Variant 2: read in the parent, merge and write in a module (secure parameter)
param appName string
param managedSettings object
param removeSettings array = []

resource site 'Microsoft.Web/sites@2024-04-01' existing = {
  name: appName
}

resource current 'Microsoft.Web/sites/config@2024-04-01' existing = {
  parent: site
  name: 'appsettings'
}

module merge 'settings-merge.bicep' = {
  name: 'appsettings-merge-write'
  params: {
    appName: appName
    currentSettings: current.list().properties
    managedSettings: managedSettings
    removeSettings: removeSettings
  }
}
