// The MCP tool get_question_sets: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var benchmarksSchemaName = 'benchmarksRequest'
var getQuestionSetsName = 'get_question_sets'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getQuestionSetsName}'
  properties: {
    displayName: 'get_question_sets'
    description: 'How a set\'s questions are dealt into question sets.'
    method: 'POST'
    urlTemplate: '/get_question_sets/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: benchmarksSchemaName
          typeName: 'GetQuestionSetsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getQuestionSetsName}'
  properties: {
    displayName: 'get_question_sets'
    description: 'How a benchmark set\'s questions are dealt into the question sets at the latest version: each stratum, how many the benchmark holds, its share and how many each set takes. Only an admin may call it. Call it when the person asks how the question sets are made up.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getQuestionSetsName)
  }
  dependsOn: [
    operation
  ]
}
