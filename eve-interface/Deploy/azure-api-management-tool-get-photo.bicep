// The MCP tool get_photo: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var photosSchemaName = 'photosRequest'
var mcpServerName = '${namePrefix}-mcp'
var getPhotoName = 'get_photo'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getPhotoName}'
  properties: {
    displayName: 'get_photo'
    description: 'One photo\'s picture, a piece at a time.'
    method: 'POST'
    urlTemplate: '/get_photo/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: photosSchemaName
          typeName: 'GetPhotoRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is one piece of the picture in Base64 and how many there are.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getPhotoName}'
  properties: {
    displayName: 'get_photo'
    description: 'The picture of one photo, a piece at a time in Base64, for a page that draws it. Only an admin may call it. A page calls it to show a photo; a chat has no use for it and calls find_photos. A photo whose picture stays on Hearth answers with where it is, and a deleted one that it was deleted.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getPhotoName)
  }
  dependsOn: [
    operation
  ]
}
