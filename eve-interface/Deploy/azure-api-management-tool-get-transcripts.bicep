// The MCP tool get_transcripts: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getTranscriptsName = 'get_transcripts'
var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getTranscriptsName}'
  properties: {
    displayName: 'get_transcripts'
    description: 'A page of the person\'s recorded turns.'
    method: 'POST'
    urlTemplate: '/get_transcripts/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'GetTranscriptsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getTranscriptsName}'
  properties: {
    displayName: 'get_transcripts'
    description: 'A page of fifty of the turns recorded for the person asking, newest first, each with when, the channel, the prompt, the response and the model, and how many were found. Searched by words, by a day or by both, in what was said, answered or pasted and in the memories made from it. Only an admin may call it. Call it when the person asks to look through what was recorded or to find a past conversation.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getTranscriptsName)
  }
  dependsOn: [
    operation
  ]
}
