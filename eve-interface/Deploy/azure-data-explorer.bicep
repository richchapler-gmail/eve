// Eve's Data Explorer cluster: one Dev(No SLA)_Standard_E2a_v4 node, with no markup and no SLA; its database is azure-data-explorer-database.bicep.
metadata description = 'Eve\'s Data Explorer cluster, with the system-assigned identity its data connection and export read as.'

param clusterName string
param location string
param skuName string = 'Dev(No SLA)_Standard_E2a_v4'

resource cluster 'Microsoft.Kusto/clusters@2023-08-15' = {
  name: clusterName
  location: location
  sku: {
    name: skuName
    tier: 'Basic'
    capacity: 1
  }
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    enableStreamingIngest: false
    publicNetworkAccess: 'Enabled'
  }
}

output queryUri string = cluster.properties.uri
