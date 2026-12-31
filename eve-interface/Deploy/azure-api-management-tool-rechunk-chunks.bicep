// The MCP tool rechunk_chunks: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var rechunkChunksName = 'rechunk_chunks'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${rechunkChunksName}'
  properties: {
    displayName: 'rechunk_chunks'
    description: 'The person\'s next Bronze chunks made to stand alone by Haiku and appended to Silver.'
    method: 'POST'
    urlTemplate: '/rechunk_chunks/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'RechunkChunksRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${rechunkChunksName}'
  properties: {
    displayName: 'rechunk_chunks'
    description: 'Reads the person asking\'s next Bronze chunks, up to six whole turns written since their last Re-Chunk, oldest first, or with a subject given, the chunks naming it in the newest six turns that do, and has Haiku rewrite each worth keeping as one sentence that stands alone, its subject named, using the two turns before it. Each statement that passes the gates is appended to Silver with the Bronze chunks behind it, a statement Silver already holds becoming a new version; one that fails is kept in the quarantine with its reason. With refused true, it reads the quarantine instead and puts back in Silver each statement today\'s gates let through, calling no model. Returns how many chunks were read, each Silver statement with its subject, kind and count, and each quarantined one with its reason. Only an admin may call it. Call it when the person asks to rechunk their chunks or make Silver.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, rechunkChunksName)
  }
  dependsOn: [
    operation
  ]
}
