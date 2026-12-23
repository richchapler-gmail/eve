// The MCP tool set_decision: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var decisionsSchemaName = 'decisionsRequest'
var mcpServerName = '${namePrefix}-mcp'
var setDecisionName = 'set_decision'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setDecisionName}'
  properties: {
    displayName: 'set_decision'
    description: 'A new decision or a change to one.'
    method: 'POST'
    urlTemplate: '/set_decision/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: decisionsSchemaName
          typeName: 'SetDecisionRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says whether it was saved and gives the decision.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setDecisionName}'
  properties: {
    displayName: 'set_decision'
    description: 'Records a decision or changes one: a field left out keeps its value, and every change is a new row, so a decision\'s history is kept whole. Only an admin may call it. Call it when the person decides something that should not be argued again, when a run learns how a platform behaves where it surprises, or when a decision is replaced.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setDecisionName)
  }
  dependsOn: [
    operation
  ]
}
