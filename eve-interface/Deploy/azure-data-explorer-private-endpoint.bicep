// The cluster's managed private endpoint to the storage account's blobs, so continuous export writes without the account opening to the internet.
metadata description = 'A Data Explorer managed private endpoint to a storage account\'s blob service; Deploy approves the pending connection after.'

param clusterName string
param storageAccountName string
param managedPrivateEndpointName string
param requestMessage string

resource cluster 'Microsoft.Kusto/clusters@2023-08-15' existing = {
  name: clusterName
}

resource endpoint 'Microsoft.Kusto/clusters/managedPrivateEndpoints@2023-08-15' = {
  parent: cluster
  name: managedPrivateEndpointName
  properties: {
    privateLinkResourceId: resourceId('Microsoft.Storage/storageAccounts', storageAccountName)
    groupId: 'blob'
    requestMessage: requestMessage
  }
}
