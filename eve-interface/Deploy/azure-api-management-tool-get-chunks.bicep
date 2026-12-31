// The MCP tool get_chunks: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getChunksName = 'get_chunks'
var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getChunksName}'
  properties: {
    displayName: 'get_chunks'
    description: 'A page of the chunks recall reads.'
    method: 'POST'
    urlTemplate: '/get_chunks/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'GetChunksRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getChunksName}'
  properties: {
    displayName: 'get_chunks'
    description: 'A page of fifty of the chunks recall reads, newest first, each with its tier, whose words, kind and text, its sources counted and named, and how many of each tier there are; searched and narrowed by tier. Given a row\'s sourceKeys, sourceSilverIds and sourceTurnIds, it reads the Bronze chunks, the Silver and the turns behind that row instead. Only an admin may call it. Call it when the person asks what chunks memory holds or what a chunk came from.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getChunksName)
  }
  dependsOn: [
    operation
  ]
}
