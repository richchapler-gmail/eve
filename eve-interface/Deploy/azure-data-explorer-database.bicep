// Eve's database on the cluster, deployed after azure-data-explorer.bicep by the same row; a year kept, a month hot.
metadata description = 'Eve\'s Data Explorer database; every table and function in it is a row of its own.'

param clusterName string
param databaseName string
param location string

resource cluster 'Microsoft.Kusto/clusters@2023-08-15' existing = {
  name: clusterName
}

resource database 'Microsoft.Kusto/clusters/databases@2023-08-15' = {
  parent: cluster
  name: databaseName
  location: location
  kind: 'ReadWrite'
  properties: {
    softDeletePeriod: 'P365D'
    hotCachePeriod: 'P31D'
  }
}
