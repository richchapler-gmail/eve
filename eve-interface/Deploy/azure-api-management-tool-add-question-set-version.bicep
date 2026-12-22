// The MCP tool add_question_set_version: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var addQuestionSetVersionName = 'add_question_set_version'
var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${addQuestionSetVersionName}'
  properties: {
    displayName: 'add_question_set_version'
    description: 'A new shuffle of the question sets.'
    method: 'POST'
    urlTemplate: '/add_question_set_version/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'AddQuestionSetVersionRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${addQuestionSetVersionName}'
  properties: {
    displayName: 'add_question_set_version'
    description: 'Deals the questions into ten new question sets with a fresh shuffle, saved as the next version; earlier versions and the evaluations drawn from them stay as they are. Only an admin may call it. Call it when the person asks for a new question set version.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, addQuestionSetVersionName)
  }
  dependsOn: [
    operation
  ]
}
