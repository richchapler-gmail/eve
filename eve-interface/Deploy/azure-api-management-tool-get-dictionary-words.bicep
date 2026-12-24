// The MCP tool get_dictionary_words: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var metadataSchemaName = 'metadataRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var getDictionaryWordsName = 'get_dictionary_words'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getDictionaryWordsName}'
  properties: {
    displayName: 'get_dictionary_words'
    description: 'The asking person\'s own dictionary.'
    method: 'POST'
    urlTemplate: '/get_dictionary_words/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: metadataSchemaName
          typeName: 'GetDictionaryWordsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getDictionaryWordsName}'
  properties: {
    displayName: 'get_dictionary_words'
    description: 'The asking person\'s own dictionary: the words their prompts keep as typed, never corrected as misspelled. Call it when the person asks what is in their dictionary.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getDictionaryWordsName)
  }
  dependsOn: [
    operation
  ]
}
