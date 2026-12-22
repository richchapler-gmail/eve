// The MCP tool get_nightly: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var getNightlyName = 'get_nightly'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getNightlyName}'
  properties: {
    displayName: 'get_nightly'
    description: 'What eve does on a schedule, read from the Data Factory.'
    method: 'POST'
    urlTemplate: '/get_nightly/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'GetNightlyRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getNightlyName}'
  properties: {
    displayName: 'get_nightly'
    description: 'What eve does on a schedule without being asked: each scheduled Data Factory pipeline, the nightly one and the wake one, with its latest run, that run\'s steps in order with their result, time taken and any error, and when its trigger fires next. Only an admin may call it. Call it when the person asks what ran last night, whether it worked, or what eve does on her own.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getNightlyName)
  }
  dependsOn: [
    operation
  ]
}
