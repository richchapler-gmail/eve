// The MCP tool set_instruction: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var setInstructionName = 'set_instruction'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setInstructionName}'
  properties: {
    displayName: 'set_instruction'
    description: 'An instruction added, changed or deleted.'
    method: 'POST'
    urlTemplate: '/set_instruction/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'SetInstructionRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setInstructionName}'
  properties: {
    displayName: 'set_instruction'
    description: 'Adds an instruction packed into every prompt, changes one\'s words by its id, or deletes one with retired true; each is a new version, so its history is kept. From a chat it only asks: the change is made when the person presses Approve at the top of eve\'s web page, so tell them it waits there. Only an admin may call it. Call it when the person asks to add, change or remove an instruction.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setInstructionName)
  }
  dependsOn: [
    operation
  ]
}
