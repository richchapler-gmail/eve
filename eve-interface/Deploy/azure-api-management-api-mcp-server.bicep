// The API MaaS in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string

var mcpServerName = '${namePrefix}-mcp'

resource api 'Microsoft.ApiManagement/service/apis@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}'
  properties: {
    type: 'mcp'
    displayName: 'MaaS'
    description: 'Eve\'s functions as MCP tools.'
    path: mcpServerName
    protocols: [
      'https'
    ]
    subscriptionRequired: false
  }
}
