// The MCP tool get_turn_averages: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getTurnAveragesName = 'get_turn_averages'
var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getTurnAveragesName}'
  properties: {
    displayName: 'get_turn_averages'
    description: 'What an average turn goes through, step by step, and how each number has moved.'
    method: 'POST'
    urlTemplate: '/get_turn_averages/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'GetTurnAveragesRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is each number\'s average, and its average on each day or month in order, null where that one has none.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getTurnAveragesName}'
  properties: {
    displayName: 'get_turn_averages'
    description: 'What an average turn of the person asking goes through, step by step: words and nodes each, memories pulled, their scores, how many were kept and how many just missed, what was packed, what was remembered of it, the answer\'s confidence and each step\'s time, over the last twelve months through last midnight, and the same day by day, or month by month once there are three. Only an admin may call it. Call it when the person asks how eve\'s recall is doing over time, or a page draws it.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getTurnAveragesName)
  }
  dependsOn: [
    operation
  ]
}
