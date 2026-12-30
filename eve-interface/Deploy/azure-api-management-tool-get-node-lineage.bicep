// The MCP tool get_node_lineage: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var getNodeLineageName = 'get_node_lineage'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getNodeLineageName}'
  properties: {
    displayName: 'get_node_lineage'
    description: 'A word or a node with the Gold, Silver and Bronze nodes, chunks and turns it came from.'
    method: 'POST'
    urlTemplate: '/get_node_lineage/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'GetNodeLineageRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getNodeLineageName}'
  properties: {
    displayName: 'get_node_lineage'
    description: 'A word on the person asking\'s graph, or one node by its id, with its whole line: the Gold and Silver nodes it is in, and each time it was said, newest first, with its sentence, its turn, the chunks that hold it and, where it was judged no thing, why. Asks no model and writes nothing. Only an admin may call it. Call it when the person asks where a node came from or what stands behind it; get_graph_selection is what is connected to it.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getNodeLineageName)
  }
  dependsOn: [
    operation
  ]
}
