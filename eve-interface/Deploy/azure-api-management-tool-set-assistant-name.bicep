// The MCP tool set_assistant_name: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var setAssistantNameName = 'set_assistant_name'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setAssistantNameName}'
  properties: {
    displayName: 'set_assistant_name'
    description: 'The asking person\'s assistant renamed.'
    method: 'POST'
    urlTemplate: '/set_assistant_name/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'SetAssistantNameRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setAssistantNameName}'
  properties: {
    displayName: 'set_assistant_name'
    description: 'Renames the asking person\'s assistant, at most 24 characters, blank for eve again; every chat answers to it from the next turn. Call it only when the person asks to rename their assistant.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setAssistantNameName)
  }
  dependsOn: [
    operation
  ]
}
