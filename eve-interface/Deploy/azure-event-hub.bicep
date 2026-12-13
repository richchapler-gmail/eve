// One hub in the namespace, deployed once per hub: records, lexicon-jobs and benchmark-jobs.
metadata description = 'One Event Hub, two partitions, a day kept.'

param namespaceName string
param eventHubName string

resource namespace 'Microsoft.EventHub/namespaces@2024-01-01' existing = {
  name: namespaceName
}

resource hub 'Microsoft.EventHub/namespaces/eventhubs@2024-01-01' = {
  parent: namespace
  name: eventHubName
  properties: {
    partitionCount: 2
    messageRetentionInDays: 1
  }
}
