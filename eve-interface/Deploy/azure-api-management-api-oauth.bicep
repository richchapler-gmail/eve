// The API Eve Sign-In in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string

var oauthApiName = '${namePrefix}-oauth'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}'
  properties: {
    displayName: 'Eve Sign-In'
    description: 'The gateway\'s own OAuth sign-in for Claude\'s connector: Entra says who you are, the gateway issues the token Eve MCP checks.'
    path: oauthApiName
    protocols: [
      'https'
    ]
    subscriptionRequired: false
  }
}
