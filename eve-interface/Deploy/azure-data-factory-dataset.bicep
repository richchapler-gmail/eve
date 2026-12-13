// What every Lookup reads through; it names no table, because each Lookup carries its own query.
metadata description = 'The factory\'s Data Explorer dataset.'

param factoryName string
param datasetName string
param linkedServiceName string

resource factory 'Microsoft.DataFactory/factories@2018-06-01' existing = {
  name: factoryName
}

resource dataset 'Microsoft.DataFactory/factories/datasets@2018-06-01' = {
  parent: factory
  name: datasetName
  properties: {
    type: 'AzureDataExplorerTable'
    description: 'What every Lookup reads through. It names no table, because each Lookup carries its own query.'
    linkedServiceName: {
      referenceName: linkedServiceName
      type: 'LinkedServiceReference'
    }
    typeProperties: {}
  }
}
