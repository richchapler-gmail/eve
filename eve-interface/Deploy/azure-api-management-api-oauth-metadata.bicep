// The API Eve Sign-In Metadata in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string

var oauthMetadataApiName = '${namePrefix}-oauth-authorization-server'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${oauthMetadataApiName}'
  properties: {
    displayName: 'Eve Sign-In Metadata'
    description: 'RFC 8414 authorization server metadata for the gateway\'s own sign-in, at the address MCP clients ask first.'
    path: '.well-known/oauth-authorization-server'
    protocols: [
      'https'
    ]
    subscriptionRequired: false
  }
}
