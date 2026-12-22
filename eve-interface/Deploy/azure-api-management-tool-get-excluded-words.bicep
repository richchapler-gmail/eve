// The MCP tool get_excluded_words: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getExcludedWordsName = 'get_excluded_words'
var mcpServerName = '${namePrefix}-mcp'
var metadataSchemaName = 'metadataRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getExcludedWordsName}'
  properties: {
    displayName: 'get_excluded_words'
    description: 'The words kept out of the graph, and those proposed.'
    method: 'POST'
    urlTemplate: '/get_excluded_words/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: metadataSchemaName
          typeName: 'GetExcludedWordsRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the excluded words and the proposals.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getExcludedWordsName}'
  properties: {
    displayName: 'get_excluded_words'
    description: 'The words kept out of Eve\'s graph whatever the lexicons call them, who excluded each and why, and the words the lexicons propose that are not on the list yet. Only an admin may call it. Call it when the person asks which words are excluded or proposed.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getExcludedWordsName)
  }
  dependsOn: [
    operation
  ]
}
