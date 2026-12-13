// The Event Hubs namespace every channel sends its records through; reached by identity only, so local (key) authentication is disabled.
metadata description = 'The Event Hubs namespace; its hubs are azure-event-hub.bicep and their consumer groups azure-event-hub-consumer-group.bicep.'

param namespaceName string
param location string

resource namespace 'Microsoft.EventHub/namespaces@2024-01-01' = {
  name: namespaceName
  location: location
  sku: {
    name: 'Standard'
    tier: 'Standard'
    capacity: 1
  }
  properties: {
    disableLocalAuth: true
    minimumTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    isAutoInflateEnabled: false
  }
}
