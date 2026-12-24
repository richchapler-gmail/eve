// The MCP tool set_model: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var setModelName = 'set_model'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setModelName}'
  properties: {
    displayName: 'set_model'
    description: 'The model one of eve\'s own jobs runs on, changed.'
    method: 'POST'
    urlTemplate: '/set_model/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'SetModelRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setModelName}'
  properties: {
    displayName: 'set_model'
    description: 'Chooses the kind of model one of eve\'s own jobs runs on, always the newest of that kind, saved as a new version and in use within a minute. It changes what the job costs and how well it is done. Only an admin may call it. Call it only when the person asks to change a job\'s model.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setModelName)
  }
  dependsOn: [
    operation
  ]
}
