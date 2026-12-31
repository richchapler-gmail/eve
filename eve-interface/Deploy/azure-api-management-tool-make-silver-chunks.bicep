// The MCP tool make_silver_chunks: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var makeSilverChunksName = 'make_silver_chunks'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${makeSilverChunksName}'
  properties: {
    displayName: 'make_silver_chunks'
    description: 'The Silver memories that the prompts in use make of named turns, written only when told to.'
    method: 'POST'
    urlTemplate: '/make_silver_chunks/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'MakeSilverChunksRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${makeSilverChunksName}'
  properties: {
    displayName: 'make_silver_chunks'
    description: 'Makes Silver memories from up to ten named turns of the person asking, each turn by itself, by whichever Silver Chunk prompts are in use, just as one is made when its Bronze lands. It writes nothing unless write is true, so it can be tried again and again, before and after a prompt is changed. Returns each turn with its memories, their kinds, the Bronze beneath them and the words they rest on, and each matter the prompts left out, which prompt did and why. With unsaved it tries words not saved yet on the same turns, so two wordings can be set side by side. A turn already made is not made again. Only an admin may call it. Call it when the person wants to try or make the Silver of particular turns, never over a whole memory.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, makeSilverChunksName)
  }
  dependsOn: [
    operation
  ]
}
