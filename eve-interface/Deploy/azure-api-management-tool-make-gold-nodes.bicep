// The MCP tool make_gold_nodes: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var makeGoldNodesName = 'make_gold_nodes'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${makeGoldNodesName}'
  properties: {
    displayName: 'make_gold_nodes'
    description: 'The Gold nodes named Silver nodes would make, every name for one thing joined, written only when told to.'
    method: 'POST'
    urlTemplate: '/make_gold_nodes/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'MakeGoldNodesRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${makeGoldNodesName}'
  properties: {
    displayName: 'make_gold_nodes'
    description: 'Makes Gold nodes, one for each real thing with every name for it joined, from Silver nodes named by id, or, to try it before any Silver is kept, from up to ten named turns. It writes nothing unless write is true, and then only from Silver nodes. Given split in place of either, it puts together the Gold nodes that stand apart for one thing: a common word\'s with no model asked, then those of one name the model says are the same, then a word and its forms, such as test and tester. Given edges, it makes the lines between them. Returns each node with its names, type, sentences and everything behind it, the pairs it was unsure of and left apart, with their sentences, and the tokens used. Only an admin may call it. Call it when the person wants to try or make Gold nodes, never over a whole memory but with split, read before it is written.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, makeGoldNodesName)
  }
  dependsOn: [
    operation
  ]
}
