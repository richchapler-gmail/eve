// The storage account Flex Consumption reads the function app's package from, under the name a person declared, since storage names are global.
metadata description = 'The storage account alone; its settings are reconciled by DeployAzureCallHandlerStorage, its blob service and containers are files of their own.'

param storageAccountName string
param location string

resource account 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: storageAccountName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    supportsHttpsTrafficOnly: true
    minimumTlsVersion: 'TLS1_2'
    allowBlobPublicAccess: false
  }
}
