// The MCP tool judge_nodes: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var judgeNodesName = 'judge_nodes'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${judgeNodesName}'
  properties: {
    displayName: 'judge_nodes'
    description: 'Whether each word on the person\'s graph that could be something other than a noun was a thing where it was said, judged by a model and kept as Silver.'
    method: 'POST'
    urlTemplate: '/judge_nodes/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'JudgeNodesRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${judgeNodesName}'
  properties: {
    displayName: 'judge_nodes'
    description: 'Reads up to 100 of the person asking\'s own words on the graph that the lexicons also know as a verb or a description, each where it was said, newest first, and has a model say whether it was a thing there, as fall is not in "let the chips fall". Each verdict is kept by word and turn and no node is changed or taken away. Returns each word with its sentence, verdict and reason, and the tokens used; with countOnly, only how many words wait and how many were judged, with no model. Only an admin may call it. Call it when the person asks which words on the graph are wrong, or to judge or count them.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, judgeNodesName)
  }
  dependsOn: [
    operation
  ]
}
