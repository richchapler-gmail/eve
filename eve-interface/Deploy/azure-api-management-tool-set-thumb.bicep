// The MCP tool set_thumb: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var evaluationSchemaName = 'evaluationRequest'
var mcpServerName = '${namePrefix}-mcp'
var setThumbName = 'set_thumb'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setThumbName}'
  properties: {
    displayName: 'set_thumb'
    description: 'A thumb on one answer.'
    method: 'POST'
    urlTemplate: '/set_thumb/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: evaluationSchemaName
          typeName: 'SetThumbRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says whether the thumb was saved.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setThumbName}'
  properties: {
    displayName: 'set_thumb'
    description: 'A thumb up or down on one evaluation answer, a trial\'s answer to one question, or none to clear it, so the answers judged bad can be read together for what they share. Only an admin may call it. Call it when the person, or eve reviewing a run, judges an answer good or bad; name it by the trialId and questionId get_run_detail gives.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setThumbName)
  }
  dependsOn: [
    operation
  ]
}
