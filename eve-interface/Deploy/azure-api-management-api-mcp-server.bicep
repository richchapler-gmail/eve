// The API eve in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string

@description('true when the MCP server already exists: it is then left alone, since a write to it takes every tool away until each is written again')
param exists bool = false

var mcpServerName = '${namePrefix}-mcp'

resource api 'Microsoft.ApiManagement/service/apis@2025-09-01-preview' = if (!exists) {
  name: '${serviceName}/${mcpServerName}'
  properties: {
    type: 'mcp'
    displayName: 'eve'
    description: 'Eve\'s functions as MCP tools.'
    path: mcpServerName
    protocols: [
      'https'
    ]
    subscriptionRequired: false
  }
}
