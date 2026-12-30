// The MCP tool get_graph_drawing: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getGraphDrawingName = 'get_graph_drawing'
var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getGraphDrawingName}'
  properties: {
    displayName: 'get_graph_drawing'
    description: 'The person\'s graph, as it is drawn.'
    method: 'POST'
    urlTemplate: '/get_graph_drawing/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'GetGraphDrawingRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getGraphDrawingName}'
  properties: {
    displayName: 'get_graph_drawing'
    description: 'The person asking\'s graph as the Graph page draws it: every node and edge with its author, type and counts, their photos among them with who is in each and where, the status line, and the nodes a search reaches within its hops, +word being that word alone. Only an admin may call it. Call it when a page draws the graph.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getGraphDrawingName)
  }
  dependsOn: [
    operation
  ]
}
