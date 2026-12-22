// The MCP tool get_words: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getWordsName = 'get_words'
var mcpServerName = '${namePrefix}-mcp'
var metadataSchemaName = 'metadataRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getWordsName}'
  properties: {
    displayName: 'get_words'
    description: 'A page of the lexicons\' words.'
    method: 'POST'
    urlTemplate: '/get_words/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: metadataSchemaName
          typeName: 'GetWordsRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the page of words and the total.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getWordsName}'
  properties: {
    displayName: 'get_words'
    description: 'A page of fifty of the words Eve\'s four lexicons hold, Treebank, WordNet, Wiktionary and Brown: what each gives a word, every part any gives it, and how many turns made it part of the graph; searched, sorted and narrowed by part and lexicon. Only an admin may call it. Call it when the person asks what the lexicons say of a word or to look through them.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getWordsName)
  }
  dependsOn: [
    operation
  ]
}
