// The API Eve Sign-In in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string
@description('the name shown for this API; an instance sharing another\'s gateway puts its prefix first, since API Management refuses two APIs of one display name')
param displayName string = 'Eve Sign-In'

var oauthApiName = '${namePrefix}-oauth'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}'
  properties: {
    displayName: displayName
    description: 'The gateway\'s own OAuth sign-in for Claude\'s connector: Entra says who you are, the gateway issues the token Eve MCP checks.'
    path: oauthApiName
    protocols: [
      'https'
    ]
    subscriptionRequired: false
  }
}
