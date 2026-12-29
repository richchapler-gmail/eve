// The MCP tool get_models: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var getModelsName = 'get_models'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getModelsName}'
  properties: {
    displayName: 'get_models'
    description: 'The size of model each of eve\'s own jobs runs on, and the model behind each size.'
    method: 'POST'
    urlTemplate: '/get_models/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'GetModelsRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getModelsName}'
  properties: {
    displayName: 'get_models'
    description: 'The size of model, Small, Medium or Large, each of eve\'s own jobs runs on, Real-Time Chunk, Re-Chunk, Distill Chunks, the Queue Manager and the Security Manager, with the model that is, who chose it and when; the model behind each size with its list price; and the evaluations\' judge, which is held. Only an admin may call it. Call it when the person asks which model does what.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getModelsName)
  }
  dependsOn: [
    operation
  ]
}
