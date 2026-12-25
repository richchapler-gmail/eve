// The MCP tool get_questions_asked: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getQuestionsAskedName = 'get_questions_asked'
var getQuestionsAskedSchemaName = 'getQuestionsAskedRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getQuestionsAskedName}'
  properties: {
    displayName: 'get_questions_asked'
    description: 'The questions lately put to the person, each with what they had already said or decided near it.'
    method: 'POST'
    urlTemplate: '/get_questions_asked/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: getQuestionsAskedSchemaName
          typeName: 'GetQuestionsAskedRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is one text: each question, when it was put, and what stood near it before, where, when, how close and in what words.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getQuestionsAskedName}'
  properties: {
    displayName: 'get_questions_asked'
    description: 'The questions eve closed an answer with lately, each with what the person had already said, approved or decided near it before she asked, so the ones they had already answered can be counted; a line of the queue or a decision written by a developer, a tester or a manager is a proposal and answers nothing. Only an admin may call it. Call it to count the questions put to the person that they had answered before, as the Team Report Card does each day.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getQuestionsAskedName)
  }
  dependsOn: [
    operation
  ]
}
