// The MCP tool distill_chunks: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var distillChunksName = 'distill_chunks'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${distillChunksName}'
  properties: {
    displayName: 'distill_chunks'
    description: 'Atomic statements two or more of the person\'s Bronze chunks in two or more turns about one subject support, distilled by Haiku from that subject\'s Silver into Gold.'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${distillChunksName}'
  properties: {
    displayName: 'distill_chunks'
    description: 'Reads up to 200 of the person asking\'s current Silver statements about one subject, the one given or their most rechunked subject with no Gold yet, has Haiku write the atomic statements two or more Bronze chunks in two or more turns behind them support, and appends each to Gold, Distilled Chunks, with the Bronze behind it. Returns the subject, how many Silver statements were read, and each Gold chunk with its kind, count, the Silver it was made from and the Bronze keys behind it. Only an admin may call it. Call it when the person asks to distill, consolidate or find what their chunks about something say.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, distillChunksName)
  }
  dependsOn: [
    operation
  ]
}
