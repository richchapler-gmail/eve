// The MCP tool get_queue_items: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getQueueItemsName = 'get_queue_items'
var mcpServerName = '${namePrefix}-mcp'
var queueSchemaName = 'queueRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getQueueItemsName}'
  properties: {
    displayName: 'get_queue_items'
    description: 'The queue\'s items, latest of each, or one item\'s history.'
    method: 'POST'
    urlTemplate: '/get_queue_items/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: queueSchemaName
          typeName: 'QueueRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the items, most important first, or one item\'s history oldest first.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getQueueItemsName}'
  properties: {
    displayName: 'get_queue_items'
    description: 'The queue of eve\'s work and the owner\'s: each item, its owner, subject, title, description, position, status and what it waits on, most important first, or as it stood at any moment; What\'s Next, the items eve takes up next; In Flight, what eve is at work on now and for how long; Burndown, the items opened, completed and still open each day; or one item\'s whole history of changes with every comment. Only an admin may call it. Call it when the person asks what is in the queue or backlog, what is next, what eve is working on, or what waits on them, or a page draws the queue.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getQueueItemsName)
  }
  dependsOn: [
    operation
  ]
}
