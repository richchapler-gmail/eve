// The MCP tool start_chunk_fold: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var startChunkFoldName = 'start_chunk_fold'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${startChunkFoldName}'
  properties: {
    displayName: 'start_chunk_fold'
    description: 'The chunk fold, run now.'
    method: 'POST'
    urlTemplate: '/start_chunk_fold/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'StartChunkFoldRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the answer as JSON.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${startChunkFoldName}'
  properties: {
    displayName: 'start_chunk_fold'
    description: 'Runs the hourly fold now: the Bronze chunks written since the last fold join the Silver they match, and at most 3 new Silver chunks are made. Only an admin may call it. Call it when the person asks to fold the chunks now.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, startChunkFoldName)
  }
  dependsOn: [
    operation
  ]
}
