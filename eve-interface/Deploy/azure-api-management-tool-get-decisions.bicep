// The MCP tool get_decisions: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var decisionsSchemaName = 'decisionsRequest'
var mcpServerName = '${namePrefix}-mcp'
var getDecisionsName = 'get_decisions'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getDecisionsName}'
  properties: {
    displayName: 'get_decisions'
    description: 'Every decision, newest first.'
    method: 'POST'
    urlTemplate: '/get_decisions/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: decisionsSchemaName
          typeName: 'GetDecisionsRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the decisions or one decision\'s history.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getDecisionsName}'
  properties: {
    displayName: 'get_decisions'
    description: 'Every decision, the owner\'s and the build\'s, each as its latest row, by kind, subject, status or words, or one decision\'s whole history: what was decided, why, what would reopen it, and the queue item it settled. Only an admin may call it. Call it before proposing a change, so nothing already settled is argued again, and when the person asks what was decided.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getDecisionsName)
  }
  dependsOn: [
    operation
  ]
}
