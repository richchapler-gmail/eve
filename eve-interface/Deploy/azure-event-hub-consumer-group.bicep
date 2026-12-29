// One consumer group on a hub, deployed once per reader, so each reads at its own pace: Data Explorer's, embed_turn's and follow_bronze's.
metadata description = 'One consumer group on one Event Hub.'

param namespaceName string
param eventHubName string
param consumerGroupName string

resource namespace 'Microsoft.EventHub/namespaces@2024-01-01' existing = {
  name: namespaceName
}

resource hub 'Microsoft.EventHub/namespaces/eventhubs@2024-01-01' existing = {
  parent: namespace
  name: eventHubName
}

resource group 'Microsoft.EventHub/namespaces/eventhubs/consumergroups@2024-01-01' = {
  parent: hub
  name: consumerGroupName
  properties: {}
}
