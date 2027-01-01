// The MCP tool compare_chunking_models: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var compareChunkingModelsName = 'compare_chunking_models'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${compareChunkingModelsName}'
  properties: {
    displayName: 'compare_chunking_models'
    description: 'The person\'s recent turns chunked again by each model worth comparing, nothing written but the Costs rows.'
    method: 'POST'
    urlTemplate: '/compare_chunking_models/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'CompareChunkingModelsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${compareChunkingModelsName}'
  properties: {
    displayName: 'compare_chunking_models'
    description: 'Chunks the person asking\'s newest turns again, five unless turns says otherwise, or the turns named by transcriptIds, as a live turn is chunked, either on the model live turns run on alone or on three, a small one with thinking off, the same at low effort and a medium one at low effort; it writes nothing to Chunks; each call still writes its Costs row. Returns, for each model, the chunks made, how many pieces it answered NONE, the kinds it filed, failures, tokens, seconds and cost per turn, and for each turn every model\'s chunks side by side. With unsaved it tries words not saved yet on the same turns, and with ownWordsBefore less of eve\'s own last answer, so two ways can be set side by side; either of those asks the live model alone unless models says All. It says what it spent, and what comparisons have spent since midnight UTC. Only an admin may call it. Call it when the person asks to compare models for chunking.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, compareChunkingModelsName)
  }
  dependsOn: [
    operation
  ]
}
