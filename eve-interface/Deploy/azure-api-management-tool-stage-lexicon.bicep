// The MCP tool stage_lexicon: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var lexiconSchemaName = 'lexiconRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var stageLexiconName = 'stage_lexicon'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${stageLexiconName}'
  properties: {
    displayName: 'stage_lexicon'
    description: 'Loads a downloaded lexicon\'s rows into its staging table; runs in Azure after it answers.'
    method: 'POST'
    urlTemplate: '/stage_lexicon/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: lexiconSchemaName
          typeName: 'LexiconRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is one text saying the step has started and where to watch it.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${stageLexiconName}'
  properties: {
    displayName: 'stage_lexicon'
    description: 'Loads a downloaded lexicon\'s rows into Data Explorer beside its table, ready for import_lexicon. Only an admin may call it; it starts the work and answers at once, and read_logs with type import shows how far it has got. Call it only when the person asks to stage a lexicon.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, stageLexiconName)
  }
  dependsOn: [
    operation
  ]
}
