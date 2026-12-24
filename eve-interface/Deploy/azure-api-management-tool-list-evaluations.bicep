// The MCP tool list_evaluations: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var evaluationSchemaName = 'evaluationRequest'
var listEvaluationsName = 'list_evaluations'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${listEvaluationsName}'
  properties: {
    displayName: 'list_evaluations'
    description: 'Lists eve\'s evaluations, or writes one out.'
    method: 'POST'
    urlTemplate: '/list_evaluations/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: evaluationSchemaName
          typeName: 'ListEvaluationsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${listEvaluationsName}'
  properties: {
    displayName: 'list_evaluations'
    description: 'Every evaluation eve holds, a line each: its id, version, name, kind, questions, model and trials; with an id, that evaluation written out as create_evaluation takes it, to copy and change. Only an admin may call it. Call it to see what evaluations exist before running or writing one.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, listEvaluationsName)
  }
  dependsOn: [
    operation
  ]
}
