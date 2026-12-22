// The MCP tool get_assistant_name: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var getAssistantNameName = 'get_assistant_name'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getAssistantNameName}'
  properties: {
    displayName: 'get_assistant_name'
    description: 'The name the asking person\'s assistant answers to.'
    method: 'POST'
    urlTemplate: '/get_assistant_name/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'GetAssistantNameRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getAssistantNameName}'
  properties: {
    displayName: 'get_assistant_name'
    description: 'The name the asking person\'s assistant answers to in every chat, eve until they choose one. Call it when the person asks what their assistant is called.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getAssistantNameName)
  }
  dependsOn: [
    operation
  ]
}
