// The MCP tool stop_hearth: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var hearthSchemaName = 'hearthRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var stopHearthName = 'stop_hearth'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${stopHearthName}'
  properties: {
    displayName: 'stop_hearth'
    description: 'Hearth cut off from eve until it is started.'
    method: 'POST'
    urlTemplate: '/stop_hearth/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: hearthSchemaName
          typeName: 'StopHearthRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says Hearth is stopped and since when.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${stopHearthName}'
  properties: {
    displayName: 'stop_hearth'
    description: 'Cuts Hearth, the owner\'s home computer where eve lives, off from eve at once: it is asked nothing, handed nothing and heard from no more until start_hearth, and a deploy does not undo it. Only an admin may call it. Call it when the person says to stop Hearth or cut it off, or thinks something is wrong with it.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, stopHearthName)
  }
  dependsOn: [
    operation
  ]
}
