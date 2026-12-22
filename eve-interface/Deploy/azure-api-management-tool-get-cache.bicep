// The MCP tool get_cache: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getCacheName = 'get_cache'
var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getCacheName}'
  properties: {
    displayName: 'get_cache'
    description: 'A page of the embedding cache.'
    method: 'POST'
    urlTemplate: '/get_cache/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'GetCacheRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getCacheName}'
  properties: {
    displayName: 'get_cache'
    description: 'A page of fifty of the texts the embedding cache holds, newest first, with how many it holds and when the newest arrived; searched. Only an admin may call it. Call it when the person asks what the cache holds.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getCacheName)
  }
  dependsOn: [
    operation
  ]
}
