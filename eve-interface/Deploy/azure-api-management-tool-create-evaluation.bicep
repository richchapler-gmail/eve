// The MCP tool create_evaluation: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var createEvaluationName = 'create_evaluation'
var evaluationSchemaName = 'evaluationRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${createEvaluationName}'
  properties: {
    displayName: 'create_evaluation'
    description: 'Saves an evaluation from its JSON, checked as the editor checks it.'
    method: 'POST'
    urlTemplate: '/create_evaluation/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: evaluationSchemaName
          typeName: 'CreateEvaluationRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${createEvaluationName}'
  properties: {
    displayName: 'create_evaluation'
    description: 'Saves an evaluation from its JSON, as list_evaluations writes one: the same id saves a new version, no id a new evaluation; checked as the desktop\'s editor checks it and refused with the reason when it is wrong. Only an admin or eve may call it. A benchmark evaluation with no questionIds draws them at random from the set\'s staged questions, one for a Smoke Test and five for a Mega Smoke Test.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, createEvaluationName)
  }
  dependsOn: [
    operation
  ]
}
