// The MCP tool get_instructions: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var getInstructionsName = 'get_instructions'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getInstructionsName}'
  properties: {
    displayName: 'get_instructions'
    description: 'The instructions packed into every prompt.'
    method: 'POST'
    urlTemplate: '/get_instructions/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'GetInstructionsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getInstructionsName}'
  properties: {
    displayName: 'get_instructions'
    description: 'The instructions in force, in the order they are packed, each with its id, who saved it and when. Only an admin may call it. Call it when the person asks what Eve\'s instructions are, or, with for, when one of eve\'s own wakes and reads its rules.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getInstructionsName)
  }
  dependsOn: [
    operation
  ]
}
