// The MCP tool list_memory_thumbs: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var listMemoryThumbsName = 'list_memory_thumbs'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${listMemoryThumbsName}'
  properties: {
    displayName: 'list_memory_thumbs'
    description: 'Every memory the person asking has turned down.'
    method: 'POST'
    urlTemplate: '/list_memory_thumbs/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'ListMemoryThumbsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${listMemoryThumbsName}'
  properties: {
    displayName: 'list_memory_thumbs'
    description: 'The memories the person asking has turned down by hand and not let back, newest first, a press at a time: when it was pressed, why if they said, and every memory it took with its tier and keys. eve calls each a butterfly and uses none of them. They are the person\'s own alone. Only an admin may call it. Call it when the person asks what they have turned down, or for their butterflies; set_memory_thumb with none lets one back.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, listMemoryThumbsName)
  }
  dependsOn: [
    operation
  ]
}
