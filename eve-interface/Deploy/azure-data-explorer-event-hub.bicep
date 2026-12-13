// Data Explorer's own reader on the Event Hub, reading as the cluster's system-assigned identity; update policies route each record on.
metadata description = 'Every record lands whole in EventHubRecords, and update policies route it to Transcripts or Logs and extract Nodes and Edges.'

param clusterName string
param databaseName string
param dataConnectionName string
param location string
param eventHubResourceId string
param consumerGroupName string
param tableName string
param mappingRuleName string

resource connection 'Microsoft.Kusto/clusters/databases/dataConnections@2023-08-15' = {
  name: '${clusterName}/${databaseName}/${dataConnectionName}'
  location: location
  kind: 'EventHub'
  properties: {
    eventHubResourceId: eventHubResourceId
    consumerGroup: consumerGroupName
    tableName: tableName
    mappingRuleName: mappingRuleName
    dataFormat: 'MULTIJSON'
    compression: 'None'
    databaseRouting: 'Single'
    managedIdentityResourceId: resourceId('Microsoft.Kusto/clusters', clusterName)
  }
}
