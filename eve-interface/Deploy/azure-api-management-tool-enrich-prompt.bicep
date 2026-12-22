// The MCP tool enrich_prompt: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var enrichPromptName = 'enrich_prompt'
var enrichSchemaName = 'enrichPromptRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${enrichPromptName}'
  properties: {
    displayName: 'enrich_prompt'
    description: 'Packs the user\'s prompt with Eve\'s instructions in force and the person\'s past turns closest to it.'
    method: 'POST'
    urlTemplate: '/enrich_prompt/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: enrichSchemaName
          typeName: 'EnrichPromptRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope, which the outbound policy unwraps for a chat; output is plain text: the Packed Prompt to answer from with its remembered turns a line each, how long it took and each step slowest first, a bullet each for the prompt\'s nouns and places, the turns packed, the prompt\'s vector and anything that could not be read, then the turns weighed.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${enrichPromptName}'
  properties: {
    displayName: 'enrich_prompt'
    description: 'Eve\'s memory, read before every answer: call it first on every message, before writing anything, since an answer given without it has no memory and is recorded as Not Enriched. Call it with only the words the user typed as prompt; it returns that prompt packed with Eve\'s instructions in force and the person\'s past turns closest to it, as the Packed Prompt to answer from. Never call it from an incognito chat: asking it records the prompt in the cache and the logs.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, enrichPromptName)
  }
  dependsOn: [
    operation
  ]
}
