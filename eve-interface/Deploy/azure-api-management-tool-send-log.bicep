// The MCP tool send_log: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var sendLogName = 'send_log'
var readLogsSchemaName = 'readLogsRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${sendLogName}'
  properties: {
    displayName: 'send_log'
    description: 'One line in Logs about what a run is doing.'
    method: 'POST'
    urlTemplate: '/send_log/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: readLogsSchemaName
          typeName: 'SendLogRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says whether the line was written.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${sendLogName}'
  properties: {
    displayName: 'send_log'
    description: 'Writes one line to eve\'s Logs about what a run of hers is doing, so she can be seen at work whatever model she runs on. Only an admin may call it. A run that no person is watching calls it when it starts, when it takes an item, at each step, when anything fails, and when it stops; read_logs with type run reads the lines back.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, sendLogName)
  }
  dependsOn: [
    operation
  ]
}
