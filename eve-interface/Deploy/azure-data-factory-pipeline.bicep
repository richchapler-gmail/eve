// One pipeline, its definition built in C# and passed whole; the costs, fold and trial rows each deploy their own with this file.
metadata description = 'One Data Factory pipeline from a definition passed as an object.'

param factoryName string
param pipelineName string
param pipeline object

resource factory 'Microsoft.DataFactory/factories@2018-06-01' existing = {
  name: factoryName
}

resource definition 'Microsoft.DataFactory/factories/pipelines@2018-06-01' = {
  parent: factory
  name: pipelineName
  properties: pipeline
}
