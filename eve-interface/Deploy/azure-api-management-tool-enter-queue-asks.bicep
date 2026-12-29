// The MCP tool enter_queue_asks: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var queueSchemaName = 'queueRequest'
var restApiName = '${namePrefix}-functions'
var enterQueueAsksName = 'enter_queue_asks'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${enterQueueAsksName}'
  properties: {
    displayName: 'enter_queue_asks'
    description: 'The queue manager on one turn: each ask in it entered on its queue item or as a new one.'
    method: 'POST'
    urlTemplate: '/enter_queue_asks/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: queueSchemaName
          typeName: 'EnterQueueAsksRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says what was entered, what was refused and the tokens the call used.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${enterQueueAsksName}'
  properties: {
    displayName: 'enter_queue_asks'
    description: 'The queue manager on one turn: reads the person asking\'s newest turn, or the newest holding search, and has a model find each ask, correction or decision in it beside the open queue items. Each is entered in the person\'s own words, added to the comment of the open item it belongs to or as a new item placed last; one whose words the turn does not hold is refused. Returns the turn read, each item entered, each ask refused with why, and the tokens the call used. Only an admin may call it. Call it when the person asks to enter a turn\'s asks into the queue or to run the queue manager.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, enterQueueAsksName)
  }
  dependsOn: [
    operation
  ]
}
