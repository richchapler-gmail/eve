// The MCP tool answer_waiting_ask: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var ownerPressSchemaName = 'ownerPressRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var answerWaitingAskName = 'answer_waiting_ask'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${answerWaitingAskName}'
  properties: {
    displayName: 'answer_waiting_ask'
    description: 'A waiting ask started or dropped.'
    method: 'POST'
    urlTemplate: '/answer_waiting_ask/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: ownerPressSchemaName
          typeName: 'AnswerWaitingAskRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is what the action answered, or that it was dropped.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${answerWaitingAskName}'
  properties: {
    displayName: 'answer_waiting_ask'
    description: 'Starts or drops one waiting ask. It answers eve\'s web page alone, where the person presses Approve or No, and refuses every chat: never call it from one.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, answerWaitingAskName)
  }
  dependsOn: [
    operation
  ]
}
