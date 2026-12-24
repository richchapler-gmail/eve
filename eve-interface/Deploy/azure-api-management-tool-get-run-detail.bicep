// The MCP tool get_run_detail: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var evaluationSchemaName = 'evaluationRequest'
var mcpServerName = '${namePrefix}-mcp'
var getRunDetailName = 'get_run_detail'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getRunDetailName}'
  properties: {
    displayName: 'get_run_detail'
    description: 'One run as data.'
    method: 'POST'
    urlTemplate: '/get_run_detail/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: evaluationSchemaName
          typeName: 'GetRunDetailRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the run as JSON.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getRunDetailName}'
  properties: {
    displayName: 'get_run_detail'
    description: 'One run as data, for the web interface\'s Run tab: each memory\'s tally, each trial, and each question, misses first, with every answer\'s response, verdict, judges\' line, criteria and Packed Prompt. Only an admin may call it. Call read_run instead to read a run in words.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getRunDetailName)
  }
  dependsOn: [
    operation
  ]
}
