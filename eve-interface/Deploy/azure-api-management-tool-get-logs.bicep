// The MCP tool get_logs: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getLogsName = 'get_logs'
var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getLogsName}'
  properties: {
    displayName: 'get_logs'
    description: 'A page of Logs as the Logs page draws it.'
    method: 'POST'
    urlTemplate: '/get_logs/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'GetLogsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getLogsName}'
  properties: {
    displayName: 'get_logs'
    description: 'A page of two hundred Logs rows as the Logs page draws them, newest first, consecutive repeats collapsed with their count and window, each row\'s detail formatted, narrowed by range, Types, Levels and a search. Only an admin may call it. Call it when a page draws Logs.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getLogsName)
  }
  dependsOn: [
    operation
  ]
}
