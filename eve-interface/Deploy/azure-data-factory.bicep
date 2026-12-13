// The Data Factory the cost capture, the fold and the trials run in, with the system-assigned identity its pipelines act as.
metadata description = 'The Data Factory alone; its linked service, dataset, pipelines and triggers are files of their own.'

param factoryName string
param location string

resource factory 'Microsoft.DataFactory/factories@2018-06-01' = {
  name: factoryName
  location: location
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    publicNetworkAccess: 'Enabled'
  }
}
