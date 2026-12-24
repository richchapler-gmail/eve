// The MCP tool list_users: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var listUsersName = 'list_users'
var mcpServerName = '${namePrefix}-mcp'
var usersSchemaName = 'usersRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${listUsersName}'
  properties: {
    displayName: 'list_users'
    description: 'Everybody who has used eve, with when and through what.'
    method: 'POST'
    urlTemplate: '/list_users/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: usersSchemaName
          typeName: 'ListUsersRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is each person with when they first and last used eve, the channel and how many transcripts.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${listUsersName}'
  properties: {
    displayName: 'list_users'
    description: 'Everybody who has used eve, the latest first: each person\'s name, when they first and last used her, the channel they last came through and how many transcripts they have, never what was said. A person added who has not used her yet is not listed. Only an admin may call it. Call it when the person asks who uses eve or when someone last did, or a page draws it.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, listUsersName)
  }
  dependsOn: [
    operation
  ]
}
