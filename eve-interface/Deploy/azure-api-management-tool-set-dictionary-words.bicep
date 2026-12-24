// The MCP tool set_dictionary_words: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var metadataSchemaName = 'metadataRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var setDictionaryWordsName = 'set_dictionary_words'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setDictionaryWordsName}'
  properties: {
    displayName: 'set_dictionary_words'
    description: 'Words added to the asking person\'s own dictionary or taken out.'
    method: 'POST'
    urlTemplate: '/set_dictionary_words/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: metadataSchemaName
          typeName: 'SetDictionaryWordsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setDictionaryWordsName}'
  properties: {
    displayName: 'set_dictionary_words'
    description: 'Adds words to the asking person\'s own dictionary, or takes them out, so the spelling pass before recall leaves each as typed, from their next message. Call it when the person says a word of theirs was wrongly corrected, or asks to add a word to their dictionary or remove one.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setDictionaryWordsName)
  }
  dependsOn: [
    operation
  ]
}
