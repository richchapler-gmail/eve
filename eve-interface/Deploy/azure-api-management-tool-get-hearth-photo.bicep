// The MCP tool get_hearth_photo: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var hearthSchemaName = 'hearthRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var getHearthPhotoName = 'get_hearth_photo'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getHearthPhotoName}'
  properties: {
    displayName: 'get_hearth_photo'
    description: 'One picture in Hearth\'s Photos folder.'
    method: 'POST'
    urlTemplate: '/get_hearth_photo/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: hearthSchemaName
          typeName: 'GetHearthPhotoRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says whether Hearth answered, and its answer.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getHearthPhotoName}'
  properties: {
    displayName: 'get_hearth_photo'
    description: 'One picture from the Photos folder of Hearth, the owner\'s home computer, drawn large enough to see whole. It answers eve\'s web page alone and refuses every chat, so that no picture reaches a model: never call it from one.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getHearthPhotoName)
  }
  dependsOn: [
    operation
  ]
}
