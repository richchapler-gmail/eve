// The MCP tool set_contest: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var setContestName = 'set_contest'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setContestName}'
  properties: {
    displayName: 'set_contest'
    description: 'A question contested or its contest withdrawn.'
    method: 'POST'
    urlTemplate: '/set_contest/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'SetContestRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setContestName}'
  properties: {
    displayName: 'set_contest'
    description: 'Contests a benchmark question, setting it aside from every draw because its expected answer is wrong, or withdraws its contest, with the reason, as the Questions page does. Only an admin may call it. Call it when the person contests a question or withdraws a contest.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setContestName)
  }
  dependsOn: [
    operation
  ]
}
