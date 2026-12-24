// The MCP tool get_waiting_asks: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var ownerPressSchemaName = 'ownerPressRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var getWaitingAsksName = 'get_waiting_asks'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getWaitingAsksName}'
  properties: {
    displayName: 'get_waiting_asks'
    description: 'What a chat asked for that waits for the person to press.'
    method: 'POST'
    urlTemplate: '/get_waiting_asks/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: ownerPressSchemaName
          typeName: 'GetWaitingAsksRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is what waits, oldest first.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getWaitingAsksName}'
  properties: {
    displayName: 'get_waiting_asks'
    description: 'What waits for the person\'s own press on eve\'s web page: each ask in plain words, exactly what would run, and when it was asked. Starting Hearth after a stop, changing eve\'s instructions and erasing recorded data begin only from that press, however a chat asks. Only an admin may call it. Call it when the person asks what is waiting for their yes, or the web page draws it.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getWaitingAsksName)
  }
  dependsOn: [
    operation
  ]
}
