// The MCP tool get_graph_selection: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getGraphSelectionName = 'get_graph_selection'
var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getGraphSelectionName}'
  properties: {
    displayName: 'get_graph_selection'
    description: 'What a pressed node or edge holds.'
    method: 'POST'
    urlTemplate: '/get_graph_selection/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'GetGraphSelectionRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getGraphSelectionName}'
  properties: {
    displayName: 'get_graph_selection'
    description: 'What one node or edge of the person asking\'s graph holds: its counts, when it was first and last named, the turns behind it and where each came from. Only an admin may call it. Call it when a node or an edge is pressed on the drawn graph.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getGraphSelectionName)
  }
  dependsOn: [
    operation
  ]
}
