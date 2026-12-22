// The MCP tool get_questions: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var benchmarksSchemaName = 'benchmarksRequest'
var getQuestionsName = 'get_questions'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getQuestionsName}'
  properties: {
    displayName: 'get_questions'
    description: 'A page of a benchmark set\'s questions.'
    method: 'POST'
    urlTemplate: '/get_questions/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: benchmarksSchemaName
          typeName: 'GetQuestionsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getQuestionsName}'
  properties: {
    displayName: 'get_questions'
    description: 'A page of fifty of a benchmark set\'s questions, narrowed by type and search, each with its expected answer, its date, how many turns it reads, and whether it stands contested and why. Only an admin may call it. Call it when the person asks what a set\'s questions are or looks for one.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getQuestionsName)
  }
  dependsOn: [
    operation
  ]
}
