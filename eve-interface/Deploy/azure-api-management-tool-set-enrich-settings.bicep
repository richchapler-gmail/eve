// The MCP tool set_enrich_settings: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var setEnrichSettingsName = 'set_enrich_settings'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setEnrichSettingsName}'
  properties: {
    displayName: 'set_enrich_settings'
    description: 'Enrich\'s packing settings changed.'
    method: 'POST'
    urlTemplate: '/set_enrich_settings/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'SetEnrichSettingsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setEnrichSettingsName}'
  properties: {
    displayName: 'set_enrich_settings'
    description: 'Changes any of Enrich\'s three packing settings, or Bronze Padding and Silver Padding, the transcripts the chunkers read around each one, each checked against its bounds and saved as a new version that the next turn packs by. Only an admin may call it. Call it when the person asks to change how memories are packed or how much the chunkers read around a transcript.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setEnrichSettingsName)
  }
  dependsOn: [
    operation
  ]
}
