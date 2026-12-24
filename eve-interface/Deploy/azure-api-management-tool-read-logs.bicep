// The MCP tool read_logs: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var readLogsName = 'read_logs'
var readLogsSchemaName = 'readLogsRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${readLogsName}'
  properties: {
    displayName: 'read_logs'
    description: 'Reads what eve wrote to Logs, as the Logs page shows it.'
    method: 'POST'
    urlTemplate: '/read_logs/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: readLogsSchemaName
          typeName: 'ReadLogsRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is one text: how many rows, then one line a row, newest first: when, Type, Level, From and the message.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${readLogsName}'
  properties: {
    displayName: 'read_logs'
    description: 'What eve wrote to her Logs: deploys, updates, test runs, turns and every error, newest first. Only an admin may call it. Call it only when the person asks about eve\'s logs, a failure or what eve did; never to answer an ordinary question.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, readLogsName)
  }
  dependsOn: [
    operation
  ]
}
