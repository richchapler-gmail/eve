// The MCP tool get_prompts: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var getPromptsName = 'get_prompts'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getPromptsName}'
  properties: {
    displayName: 'get_prompts'
    description: 'Every prompt eve sends to a model, with what it does and the size of model it runs on.'
    method: 'POST'
    urlTemplate: '/get_prompts/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'GetPromptsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getPromptsName}'
  properties: {
    displayName: 'get_prompts'
    description: 'Every prompt eve sends to a model in her own jobs, whole and as it is sent: its name, what it does in one line, what else it is asked for, the size of model it runs on, what a call of it costs there and what the last day\'s calls came to, its length in words, its words, and whether they can be changed, with the version in force. With history, every version of one, with who, when, why and what changed. Only an admin may call it. Call it when the person asks what eve\'s prompts are or what one of them says.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getPromptsName)
  }
  dependsOn: [
    operation
  ]
}
