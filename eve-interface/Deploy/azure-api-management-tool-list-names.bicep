// The MCP tool list_names: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var listNamesName = 'list_names'
var mcpServerName = '${namePrefix}-mcp'
var metadataSchemaName = 'metadataRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${listNamesName}'
  properties: {
    displayName: 'list_names'
    description: 'The names the asking person\'s turns say.'
    method: 'POST'
    urlTemplate: '/list_names/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: metadataSchemaName
          typeName: 'ListNamesRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is each name with its turns.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${listNamesName}'
  properties: {
    displayName: 'list_names'
    description: 'The names the asking person\'s turns say, a kind of noun no lexicon knows, each with how many turns say it, how many of them are the person\'s own words and when last; a wrong one is blocked with set_excluded_words. Only an admin may call it. Call it when the person asks which names Eve has picked up.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, listNamesName)
  }
  dependsOn: [
    operation
  ]
}
