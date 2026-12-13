// The API Eve MCP Protected Resource Metadata in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string

var protectedResourceApiName = '${namePrefix}-oauth-protected-resource'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${protectedResourceApiName}'
  properties: {
    displayName: 'Eve MCP Protected Resource Metadata'
    description: 'Where Claude learns which sign-in Eve MCP asks for (RFC 9728).'
    path: '.well-known/oauth-protected-resource'
    protocols: [
      'https'
    ]
    subscriptionRequired: false
  }
}
