// The MCP tool get_citation: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getCitationName = 'get_citation'
var getCitationSchemaName = 'getCitationRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getCitationName}'
  properties: {
    displayName: 'get_citation'
    description: 'The exact exchange behind a memory, the caller\'s own turns alone.'
    method: 'POST'
    urlTemplate: '/get_citation/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: getCitationSchemaName
          typeName: 'GetCitationRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is one text: each exchange found, newest first, its turn, time, what was asked and what eve answered.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getCitationName}'
  properties: {
    displayName: 'get_citation'
    description: 'The exact exchange behind a memory eve packed: what was asked and what eve answered, when. Call it only when the person asks where a memory came from or wants it word for word; pass the memory\'s words as the Packed Prompt gave them.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getCitationName)
  }
  dependsOn: [
    operation
  ]
}
