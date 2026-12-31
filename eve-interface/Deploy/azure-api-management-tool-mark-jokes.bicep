// The MCP tool mark_jokes: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var markJokesName = 'mark_jokes'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${markJokesName}'
  properties: {
    displayName: 'mark_jokes'
    description: 'The person\'s chunks named by key filed as jokes, and the Silver standing on jokes alone ended.'
    method: 'POST'
    urlTemplate: '/mark_jokes/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'MarkJokesRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${markJokesName}'
  properties: {
    displayName: 'mark_jokes'
    description: 'Files the person asking\'s chunks, named by turn and key as get_transcript_turn gives them, as jokes: each stays on Transcripts with its badge and is never recalled again. Silver standing on jokes alone is ended, and Gold standing on one is returned so distill_chunks can make its subject\'s again. Nothing is deleted, and kind files a chunk back as what it was, though ended Silver is not remade. Only an admin may call it. Call it only for chunks each read and judged a joke, since a true thing filed as one is forgotten.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, markJokesName)
  }
  dependsOn: [
    operation
  ]
}
