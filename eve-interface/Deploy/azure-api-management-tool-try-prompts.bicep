// The MCP tool try_prompts: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var tryPromptsName = 'try_prompts'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${tryPromptsName}'
  properties: {
    displayName: 'try_prompts'
    description: 'Words put through the prompts in use, step by step, and nothing kept.'
    method: 'POST'
    urlTemplate: '/try_prompts/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'TryPromptsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${tryPromptsName}'
  properties: {
    displayName: 'try_prompts'
    description: 'Shows what each prompt eve makes memories with does to some words: they go through Bronze, Silver and Silver Node as something said would, with what every call was given and gave back, its cost and its time, and at the end the Silver with its Bronze and the words that would be on the graph. Each call of the tool goes one step further: while done is false, call it again with the same words, saidAt as it was answered, and every one of calls so far in replies. Nothing is written to memory. Only an admin may call it. Call it when the person asks to try a prompt, or what a new wording of one would do before it is saved.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, tryPromptsName)
  }
  dependsOn: [
    operation
  ]
}
