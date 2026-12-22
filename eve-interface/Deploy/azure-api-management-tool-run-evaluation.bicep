// The MCP tool run_evaluation: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var evaluationSchemaName = 'evaluationRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var runEvaluationName = 'run_evaluation'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${runEvaluationName}'
  properties: {
    displayName: 'run_evaluation'
    description: 'Queues and starts a run of an evaluation.'
    method: 'POST'
    urlTemplate: '/run_evaluation/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: evaluationSchemaName
          typeName: 'RunEvaluationRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${runEvaluationName}'
  properties: {
    displayName: 'run_evaluation'
    description: 'Runs an evaluation\'s latest version: queues each of its trials and starts the trial pipeline for each, as the desktop\'s Run does, and answers with the run\'s id at once; the run plays in Azure afterward. Held to Smoke Test sizes, 20 questions and 4 trials; a bigger run is started on the desktop. Only an admin or eve may call it. Watch it with read_run and its cost with read_logs.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, runEvaluationName)
  }
  dependsOn: [
    operation
  ]
}
