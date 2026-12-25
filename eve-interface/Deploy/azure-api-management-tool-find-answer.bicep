// The MCP tool find_answer: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var findAnswerName = 'find_answer'
var findAnswerSchemaName = 'findAnswerRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${findAnswerName}'
  properties: {
    displayName: 'find_answer'
    description: 'What the person already said or decided nearest to a question, before it is put to them.'
    method: 'POST'
    urlTemplate: '/find_answer/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: findAnswerSchemaName
          typeName: 'FindAnswerRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is one text: each answer found, nearest first, where it stands, when, how close it comes and its words, or that nothing comes near.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${findAnswerName}'
  properties: {
    displayName: 'find_answer'
    description: 'Looks for the answer before a question is put to the person: what they already said, what they approved on the queue and the decisions in force, nearest to the question first, with when, in what words and who wrote each line of the queue and each decision: one written by a developer, a tester or a manager is a proposal and settles nothing. Only an admin may call it. Call it before asking the person to approve, choose or confirm anything, with the question as it would be asked; if the answer is there, act on it and do not ask.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, findAnswerName)
  }
  dependsOn: [
    operation
  ]
}
