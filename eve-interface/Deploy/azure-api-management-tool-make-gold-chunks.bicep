// The MCP tool make_gold_chunks: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var makeGoldChunksName = 'make_gold_chunks'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${makeGoldChunksName}'
  properties: {
    displayName: 'make_gold_chunks'
    description: 'The Gold that the prompts in use would make of a few Silver memories, shown, and kept only when asked.'
    method: 'POST'
    urlTemplate: '/make_gold_chunks/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'MakeGoldChunksRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${makeGoldChunksName}'
  properties: {
    displayName: 'make_gold_chunks'
    description: 'Shows the Gold memories that would be made from up to five Silver memories of the person asking, and keeps them only when keep is true: a Gold made from an older Gold is its next version, and every version stays. For each it looks back for the Silver and Gold closest to it by cosine similarity, said by the same one, the person or eve, and whichever Gold Chunk prompts are in use join the facts that are about the same subject and topic into one and word it better; a fact with nothing to join is a Gold alone. Returns, for each, the memories close to it with their scores, what each prompt left and said of each memory, and the Gold with every Gold, Silver, Bronze and transcript id behind it, or why none was made. Only an admin may call it. Call it when the person wants to see what Gold would be made of particular memories or the newest ones, never over a whole memory, and with keep only when the person asks for that Gold to be kept.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, makeGoldChunksName)
  }
  dependsOn: [
    operation
  ]
}
