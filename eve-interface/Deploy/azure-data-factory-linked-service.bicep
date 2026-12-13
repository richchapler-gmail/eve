// Data Explorer as the factory reaches it, as its system-assigned identity, so there is no service principal and no secret.
metadata description = 'The factory\'s Data Explorer linked service.'

param factoryName string
param linkedServiceName string
param dataExplorerEndpoint string
param dataExplorerDatabase string

resource factory 'Microsoft.DataFactory/factories@2018-06-01' existing = {
  name: factoryName
}

resource linkedService 'Microsoft.DataFactory/factories/linkedservices@2018-06-01' = {
  parent: factory
  name: linkedServiceName
  properties: {
    type: 'AzureDataExplorer'
    description: 'Azure Data Explorer, reached as the factory\'s system-assigned identity; no service principal and no secret.'
    typeProperties: {
      endpoint: dataExplorerEndpoint
      database: dataExplorerDatabase
    }
  }
}
