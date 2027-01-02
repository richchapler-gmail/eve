// The MCP tool backfill_nodes: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var backfillNodesName = 'backfill_nodes'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${backfillNodesName}'
  properties: {
    displayName: 'backfill_nodes'
    description: 'A few older turns that say a word read into nodes, Bronze to Gold, written only when told to.'
    method: 'POST'
    urlTemplate: '/backfill_nodes/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'BackfillNodesRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the answer as JSON.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${backfillNodesName}'
  properties: {
    displayName: 'backfill_nodes'
    description: 'Reads turns said before the Bronze Node prompt into nodes, a word and its family at a time, such as review with reviews and reviewer: up to ten turns that hold one of them and no prompt has read, newest first, or ten named by id. Returns for each turn what was said, the things and joins Bronze named and the Silver made of them, and, when only tried, the Gold they would make. It writes nothing unless write is true, so the same turns can be tried again and again by id, with words not saved yet too. Only an admin may call it. Call it when the person wants older turns on the graph, tried and read before it is written, never over a whole memory.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, backfillNodesName)
  }
  dependsOn: [
    operation
  ]
}
