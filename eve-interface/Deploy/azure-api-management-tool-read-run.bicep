// The MCP tool read_run: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var evaluationSchemaName = 'evaluationRequest'
var mcpServerName = '${namePrefix}-mcp'
var readRunName = 'read_run'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${readRunName}'
  properties: {
    displayName: 'read_run'
    description: 'A run\'s trials, or the newest runs.'
    method: 'POST'
    urlTemplate: '/read_run/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: evaluationSchemaName
          typeName: 'ReadRunRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is one text.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${readRunName}'
  properties: {
    displayName: 'read_run'
    description: 'How a run stands: each trial\'s status, memory, model and how it ended, and how many have ended, then each memory\'s Benchmark Score and every question with what was expected and each answer\'s verdict and the judges\' lines; with no run named, the newest runs of every evaluation. Only an admin may call it. Call it to watch a run run_evaluation started and to read its result.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, readRunName)
  }
  dependsOn: [
    operation
  ]
}
