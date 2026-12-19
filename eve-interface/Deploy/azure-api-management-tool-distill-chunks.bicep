// The MCP tool distill_chunks: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var distillChunksName = 'distill_chunks'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${distillChunksName}'
  properties: {
    displayName: 'distill_chunks'
    description: 'Atomic facts two or more of the person\'s chunks about one subject support, distilled by Haiku into Gold.'
    method: 'POST'
    urlTemplate: '/distill_chunks/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'DistillChunksRequest'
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
  name: '${serviceName}/${mcpServerName}/${distillChunksName}'
  properties: {
    displayName: 'distill_chunks'
    description: 'Reads up to 200 of the person asking\'s chunks about one subject, the one given or their most named subject with no Gold yet, has Haiku write the atomic facts two or more of them support, and appends each to Gold, Distilled Chunks, with the chunks behind it. Returns the subject, how many chunks were read, and each Gold chunk with its kind, count and the Bronze chunks behind it. Only an admin may call it. Call it when the person asks to distill, consolidate or find what their chunks about something say.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, distillChunksName)
  }
  dependsOn: [
    operation
  ]
}
