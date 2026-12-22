// The API Eve Sign-In Metadata in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string
@description('the name shown for this API; an instance sharing another\'s gateway puts its prefix first, since API Management refuses two APIs of one display name')
param displayName string = 'Eve Sign-In Metadata'

@description('The well-known path for the instance that owns the gateway; a sharing instance\'s is its issuer\'s own, inserted after it as RFC 8414 allows')
param apiPath string = '.well-known/oauth-authorization-server'

var oauthMetadataApiName = '${namePrefix}-oauth-authorization-server'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${oauthMetadataApiName}'
  properties: {
    displayName: displayName
    description: 'RFC 8414 authorization server metadata for the gateway\'s own sign-in, at the address MCP clients ask first.'
    path: apiPath
    protocols: [
      'https'
    ]
    subscriptionRequired: false
  }
}
