// The storage account's blob service with soft delete on blobs and containers, so an export overwritten or removed can be recovered.
metadata description = 'A storage account\'s blob service, keeping deleted blobs and containers for the given days.'

param storageAccountName string
param deleteRetentionDays int

resource account 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
  name: storageAccountName
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: account
  name: 'default'
  properties: {
    deleteRetentionPolicy: {
      enabled: true
      days: deleteRetentionDays
    }
    containerDeleteRetentionPolicy: {
      enabled: true
      days: deleteRetentionDays
    }
  }
}
