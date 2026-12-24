// The MCP tool get_functions: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getFunctionsName = 'get_functions'
var mcpServerName = '${namePrefix}-mcp'
var functionsSchemaName = 'functionsRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getFunctionsName}'
  properties: {
    displayName: 'get_functions'
    description: 'Every function eve has, where it runs, what calls it and what it does.'
    method: 'POST'
    urlTemplate: '/get_functions/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: functionsSchemaName
          typeName: 'GetFunctionsRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is each function with where it runs, what calls it and what it does.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getFunctionsName}'
  properties: {
    displayName: 'get_functions'
    description: 'Every function eve has, read from where it runs: its name, whether it lives in the function app or in Data Explorer, what calls it, and what it does. One that is also an MCP tool has no words here, since they are the tool\'s own description. Only an admin may call it. Call it when the person asks what functions eve has or what one of them does, or a page lists them.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getFunctionsName)
  }
  dependsOn: [
    operation
  ]
}
