// The MCP tool make_silver_nodes: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var makeSilverNodesName = 'make_silver_nodes'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${makeSilverNodesName}'
  properties: {
    displayName: 'make_silver_nodes'
    description: 'The Silver nodes the person\'s words in named turns would make, mistakes out and the forms of one word together, written only when told to.'
    method: 'POST'
    urlTemplate: '/make_silver_nodes/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'MakeSilverNodesRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${makeSilverNodesName}'
  properties: {
    displayName: 'make_silver_nodes'
    description: 'Makes Silver nodes from the person asking\'s own words in up to ten named turns: a word that was no thing where it was said is left out, and forms of one word that mean the same thing, such as button and buttons, are one node. Two prompts do it, Judge Words and Group Words, which can be changed with set_prompt. It writes nothing unless write is true, so it can be tried again and again. Returns each node with its forms, type, sentences and the Bronze nodes, chunks and turns behind it, each word left out and why, what of a reply could not be read, and the tokens used. A thing already in a Silver node from another turn gets a second one here, and make_gold_nodes joins them. Words already in a Silver node, already judged no thing or excluded are not read again. Only an admin may call it. Call it when the person wants to try or make Silver nodes, never over a whole memory.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, makeSilverNodesName)
  }
  dependsOn: [
    operation
  ]
}
