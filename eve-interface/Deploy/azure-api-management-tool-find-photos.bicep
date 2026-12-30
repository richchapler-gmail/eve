// The MCP tool find_photos: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var photosSchemaName = 'photosRequest'
var mcpServerName = '${namePrefix}-mcp'
var findPhotosName = 'find_photos'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${findPhotosName}'
  properties: {
    displayName: 'find_photos'
    description: 'Photos by the meaning of their words, or the newest.'
    method: 'POST'
    urlTemplate: '/find_photos/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: photosSchemaName
          typeName: 'FindPhotosRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the photos.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${findPhotosName}'
  properties: {
    displayName: 'find_photos'
    description: 'Finds the person\'s photos by what is in them, in plain words, nearest first, or the newest when nothing is searched for: each photo\'s name, who is in it, where, when and how sure, and what is going on; the picture itself is shown on eve\'s web page under Memory, Photos, or, where it stays on Hearth, the home computer, is at keptAt in its Storage share. Only an admin may call it. Call it when the person asks for a photo or picture of someone, somewhere or something.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, findPhotosName)
  }
  dependsOn: [
    operation
  ]
}
