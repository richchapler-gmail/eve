// The MCP tool set_excluded_words: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var metadataSchemaName = 'metadataRequest'
var restApiName = '${namePrefix}-functions'
var setExcludedWordsName = 'set_excluded_words'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setExcludedWordsName}'
  properties: {
    displayName: 'set_excluded_words'
    description: 'Words excluded from the graph or brought back.'
    method: 'POST'
    urlTemplate: '/set_excluded_words/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: metadataSchemaName
          typeName: 'SetExcludedWordsRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says whether it saved and gives the list as it now stands.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setExcludedWordsName}'
  properties: {
    displayName: 'set_excluded_words'
    description: 'Excludes words from Eve\'s graph, or brings them back with excluded false; each is a new row, so the latest stands. Only an admin may call it. Call it when the person asks to exclude a word or bring one back.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setExcludedWordsName)
  }
  dependsOn: [
    operation
  ]
}
