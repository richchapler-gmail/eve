// The MCP tool get_graph: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getGraphName = 'get_graph'
var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getGraphName}'
  properties: {
    displayName: 'get_graph'
    description: 'A page of the graph\'s nodes and one node\'s links.'
    method: 'POST'
    urlTemplate: '/get_graph/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'GetGraphRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getGraphName}'
  properties: {
    displayName: 'get_graph'
    description: 'A page of fifty of the graph\'s nodes, most named first, each with how many turns name it and when last, and with a node named, what it links to and is linked from. Only an admin may call it. Call it when the person asks what the graph holds.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getGraphName)
  }
  dependsOn: [
    operation
  ]
}
