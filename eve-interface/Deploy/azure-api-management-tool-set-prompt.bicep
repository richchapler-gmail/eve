// The MCP tool set_prompt: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var setPromptName = 'set_prompt'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setPromptName}'
  properties: {
    displayName: 'set_prompt'
    description: 'A prompt\'s words changed, or an earlier version put back.'
    method: 'POST'
    urlTemplate: '/set_prompt/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'SetPromptRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setPromptName}'
  properties: {
    displayName: 'set_prompt'
    description: 'Changes the words of one prompt eve sends to a model, or puts an earlier version back; each change is a new version with who, when and why, and the next call uses it. Only those get_prompts marks changeable. From a chat it only asks: the change is made when the person presses Approve at the top of eve\'s web page, so tell them it waits there. Only an admin may call it. Call it when the person asks to change a prompt.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setPromptName)
  }
  dependsOn: [
    operation
  ]
}
