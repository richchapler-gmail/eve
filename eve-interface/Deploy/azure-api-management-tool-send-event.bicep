// The MCP tool send_event: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var sendEventName = 'send_event'
var transcribeSchemaName = 'transcribeTurnRequest'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${sendEventName}'
  properties: {
    displayName: 'send_event'
    description: 'Sends one turn, the message and the answer, to Eve\'s memory, which records and embeds it offline.'
    method: 'POST'
    urlTemplate: '/send_event/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: transcribeSchemaName
          typeName: 'TranscribeTurnRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is one line saying the turn was recorded, its id, whether both vectors were made and how long it took, or what failed; the whole record when detail is true.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${sendEventName}'
  properties: {
    displayName: 'send_event'
    description: 'Eve\'s memory of this conversation: records one turn, with only the words the user typed as prompt, anything they pasted or attached as pasted, and the whole answer as response, so Eve remembers it. Write nothing before calling it: call it with the answer you are about to give as response, then give that answer once, after it. What the user said out loud before this message and is not sent yet goes in call. Never call it from an incognito chat: nothing from one is recorded.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, sendEventName)
  }
  dependsOn: [
    operation
  ]
}
