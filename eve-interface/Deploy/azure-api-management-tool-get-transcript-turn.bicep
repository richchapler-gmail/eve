// The MCP tool get_transcript_turn: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getTranscriptTurnName = 'get_transcript_turn'
var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getTranscriptTurnName}'
  properties: {
    displayName: 'get_transcript_turn'
    description: 'One of the person\'s recorded turns, whole.'
    method: 'POST'
    urlTemplate: '/get_transcript_turn/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'GetTranscriptTurnRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getTranscriptTurnName}'
  properties: {
    displayName: 'get_transcript_turn'
    description: 'One of the turns recorded for the person asking, newest first by page, whole as the Transcripts page draws it: the prompt and response with their words, locations, summaries and chunks, the Packed Prompt, why each memory was packed with its score, the turn\'s timeline and its analysis. Only an admin may call it. Call it when the person asks to read one recorded turn in full.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getTranscriptTurnName)
  }
  dependsOn: [
    operation
  ]
}
