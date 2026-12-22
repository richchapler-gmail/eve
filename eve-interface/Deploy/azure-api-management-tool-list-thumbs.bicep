// The MCP tool list_thumbs: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var evaluationSchemaName = 'evaluationRequest'
var mcpServerName = '${namePrefix}-mcp'
var listThumbsName = 'list_thumbs'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${listThumbsName}'
  properties: {
    displayName: 'list_thumbs'
    description: 'The answers holding a thumb, read together.'
    method: 'POST'
    urlTemplate: '/list_thumbs/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: evaluationSchemaName
          typeName: 'ListThumbsRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is each answer holding the thumb, with its question, expected answer, response and judges.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${listThumbsName}'
  properties: {
    displayName: 'list_thumbs'
    description: 'Every evaluation answer whose thumb is down, or up when asked, across the newest runs that hold one, each with its question, what was expected, what was answered and the judges\' line, so the answers judged bad are read together for what they share. Only an admin may call it. Call it when the person asks what the bad answers have in common, or eve reviews what she gets wrong.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, listThumbsName)
  }
  dependsOn: [
    operation
  ]
}
