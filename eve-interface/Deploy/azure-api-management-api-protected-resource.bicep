// The API Eve MCP Protected Resource Metadata in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string
@description('the name shown for this API; an instance sharing another\'s gateway puts its prefix first, since API Management refuses two APIs of one display name')
param displayName string = 'Eve MCP Protected Resource Metadata'

@description('The well-known path for the instance that owns the gateway; a sharing instance\'s is its server\'s own, inserted after it as RFC 9728 allows')
param apiPath string = '.well-known/oauth-protected-resource'

var protectedResourceApiName = '${namePrefix}-oauth-protected-resource'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${protectedResourceApiName}'
  properties: {
    displayName: displayName
    description: 'Where Claude learns which sign-in Eve MCP asks for (RFC 9728).'
    path: apiPath
    protocols: [
      'https'
    ]
    subscriptionRequired: false
  }
}
