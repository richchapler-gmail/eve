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
    description: 'A prompt\'s words, name, place, size or use changed, an earlier version put back, or a prompt added.'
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
    description: 'Changes one prompt eve sends to a model: its words, its name, its place among its tier\'s, its size, or whether it is in use; puts an earlier version back; or, with a new name and a tier, adds one. A tier runs whichever of its prompts are in use, in their order. Each change is a new version with who, when and why, in use within a minute, and nothing is ever deleted. Only those get_prompts marks changeable. From a chat, new words you showed the person exactly and they have just said yes to are saved at once, with their yes in personSaid; send your answer that showed them before you call this. Anything else only asks: the change is made when the person presses Approve at the top of eve\'s web page, so tell them it waits there. Only an admin may call it. Call it when the person asks to change, rename, add, move or turn off a prompt.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setPromptName)
  }
  dependsOn: [
    operation
  ]
}
