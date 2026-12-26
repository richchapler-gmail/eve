// The MCP tool add_photo: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var photosSchemaName = 'photosRequest'
var mcpServerName = '${namePrefix}-mcp'
var addPhotoName = 'add_photo'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${addPhotoName}'
  properties: {
    displayName: 'add_photo'
    description: 'A photo added to memory, in one piece or several.'
    method: 'POST'
    urlTemplate: '/add_photo/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: photosSchemaName
          typeName: 'AddPhotoRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says whether it was added and gives the photo.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${addPhotoName}'
  properties: {
    displayName: 'add_photo'
    description: 'Adds one photo to the person\'s memory: its words, who is in it, where, when and what is going on, and either the picture, kept private, sent whole or in pieces and its words written inside it, or keptAt, where the file stays on Hearth, in which case no picture is sent and the fingerprint is that file\'s. The words come from the person: an unknown is left out, never guessed, and nobody is named from their face. The same picture added again has its words corrected. Only an admin may call it. Call it when the person asks to add a photo.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, addPhotoName)
  }
  dependsOn: [
    operation
  ]
}
