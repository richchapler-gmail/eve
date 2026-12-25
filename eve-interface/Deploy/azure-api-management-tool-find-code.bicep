// The MCP tool find_code: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var findCodeName = 'find_code'
var mcpServerName = '${namePrefix}-mcp'
var functionsSchemaName = 'functionsRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${findCodeName}'
  properties: {
    displayName: 'find_code'
    description: 'Where in eve\'s own code something is done, from its index.'
    method: 'POST'
    urlTemplate: '/find_code/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: functionsSchemaName
          typeName: 'FindCodeRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is how many pieces the index holds, and the pieces found: name, kind, where, what each does, what it calls and what calls it.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${findCodeName}'
  properties: {
    displayName: 'find_code'
    description: 'Where in eve\'s own code something is done, from an index rebuilt at every update: the pieces nearest to some words, each with its name, its file and lines, what it does, what it calls and what calls it, or the pieces most others call when no words are given. Only an admin may call it. Call it when the person asks how eve does something, such as how she forgets, or where in her code it is.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, findCodeName)
  }
  dependsOn: [
    operation
  ]
}
