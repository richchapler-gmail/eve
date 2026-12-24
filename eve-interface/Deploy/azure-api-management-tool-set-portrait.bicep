// The MCP tool set_portrait: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var photosSchemaName = 'photosRequest'
var mcpServerName = '${namePrefix}-mcp'
var setPortraitName = 'set_portrait'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setPortraitName}'
  properties: {
    displayName: 'set_portrait'
    description: 'A node\'s picture on the graph, set or taken off.'
    method: 'POST'
    urlTemplate: '/set_portrait/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: photosSchemaName
          typeName: 'SetPortraitRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says whether it was set.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setPortraitName}'
  properties: {
    displayName: 'set_portrait'
    description: 'Puts a small picture on one node of the person\'s graph, or takes it off when no picture is given. The person chooses it on the Photos page by pressing on the face; nobody is ever named from their face. Only an admin may call it. A page calls it; a chat has no use for it.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setPortraitName)
  }
  dependsOn: [
    operation
  ]
}
