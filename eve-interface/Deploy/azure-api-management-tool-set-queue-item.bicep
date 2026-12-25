// The MCP tool set_queue_item: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var queueSchemaName = 'queueRequest'
var restApiName = '${namePrefix}-functions'
var setQueueItemName = 'set_queue_item'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setQueueItemName}'
  properties: {
    displayName: 'set_queue_item'
    description: 'A new queue item, or a change to one.'
    method: 'POST'
    urlTemplate: '/set_queue_item/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: queueSchemaName
          typeName: 'SetQueueItemRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says whether it was saved and gives the item.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setQueueItemName}'
  properties: {
    displayName: 'set_queue_item'
    description: 'Adds an item to the queue or changes one: a field left out keeps its value, and every change is a new row, so the item\'s history is kept whole. Only an admin may call it. Call it when the person asks to add, reorder, describe, finish or drop an item, or when eve records what she is waiting on. To move a whole list in, or change many items, send them as items in one call.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setQueueItemName)
  }
  dependsOn: [
    operation
  ]
}
