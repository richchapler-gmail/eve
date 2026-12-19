// The MCP tool propose_concepts: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var proposeConceptsName = 'propose_concepts'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${proposeConceptsName}'
  properties: {
    displayName: 'propose_concepts'
    description: 'Concepts two or more of the person\'s chunks naming one noun share, proposed by Haiku and appended to Silver.'
    method: 'POST'
    urlTemplate: '/propose_concepts/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'ProposeConceptsRequest'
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
  name: '${serviceName}/${mcpServerName}/${proposeConceptsName}'
  properties: {
    displayName: 'propose_concepts'
    description: 'Reads up to 200 of the person asking\'s chunks that name one noun, the one given or their most named noun with no concepts yet, has Haiku propose what two or more of them say in common, and appends each concept to the Silver chunks with the chunks behind it. Returns the noun, how many chunks were read, and each concept with its kind, count and statements. Only an admin may call it. Call it when the person asks to fold, consolidate or find concepts in their chunks.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, proposeConceptsName)
  }
  dependsOn: [
    operation
  ]
}
