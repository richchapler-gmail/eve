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
    description: 'The whole Silver memories one conversation or a few named turns would make, written only when told to.'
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
    description: 'Makes whole Silver memories, each a full account of one matter in one to three sentences, from one conversation or from named turns of the person asking: small calls find the matters, write each, check them, mend what was refused, thin or missing, and check again. It writes nothing unless write is true. Returns each memory kept and each matter dropped with why, its Bronze chunks and turns, the known facts found and which were used, and what each step took in calls, tokens and dollars. It can take over three minutes. Only an admin may call it. Call it when the person wants to try or make whole Silver memories, never over a whole memory; rechunk_chunks makes a line from each chunk instead.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, makeSilverChunksName)
  }
  dependsOn: [
    operation
  ]
}
