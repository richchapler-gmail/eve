// The MCP tool get_hearth_status: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var hearthSchemaName = 'hearthRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var getHearthStatusName = 'get_hearth_status'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getHearthStatusName}'
  properties: {
    displayName: 'get_hearth_status'
    description: 'Hearth asked how it is, through Eve Remote, and its answer or why none came.'
    method: 'POST'
    urlTemplate: '/get_hearth_status/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: hearthSchemaName
          typeName: 'GetHearthStatusRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getHearthStatusName}'
  properties: {
    displayName: 'get_hearth_status'
    description: 'Asks Hearth, the owner\'s home computer where eve lives, how it is, through Eve Remote: its service, which only calls out, answers within 30 seconds, or the answer says why not: stopped, not calling in, or silent, and when it last called. Only an admin may call it. Call it when the person asks how Hearth is or whether eve can reach it.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getHearthStatusName)
  }
  dependsOn: [
    operation
  ]
}
