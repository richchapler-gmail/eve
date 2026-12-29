// The MCP tool get_enrich_settings: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var getEnrichSettingsName = 'get_enrich_settings'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getEnrichSettingsName}'
  properties: {
    displayName: 'get_enrich_settings'
    description: 'The two settings Enrich packs by, Bronze Padding and Silver Padding, what the chunkers read around a transcript, and every rule recall goes by.'
    method: 'POST'
    urlTemplate: '/get_enrich_settings/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'GetEnrichSettingsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getEnrichSettingsName}'
  properties: {
    displayName: 'get_enrich_settings'
    description: 'The two settings Enrich packs memories by, and Bronze Padding and Silver Padding, the transcripts the chunkers read around each one, each its live value, bounds and what it does; and rules, every rule that decides which memories come back, in plain words, with whose word it stands on and the decision that records it. Only an admin may call it. Call it when the person asks how packing is set or why a memory came back.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getEnrichSettingsName)
  }
  dependsOn: [
    operation
  ]
}
