// The API eve Web Interface in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string
@description('the name shown for this API; an instance sharing another\'s gateway puts its prefix first, since API Management refuses two APIs of one display name')
param displayName string = 'eve Web Interface'

var webInterfaceApiName = '${namePrefix}-web-interface'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${webInterfaceApiName}'
  properties: {
    displayName: displayName
    description: 'The web interface, version zero: one page the gateway serves itself, signing in through the gateway\'s own OAuth and reading eve through Eve MCP alone.'
    path: namePrefix
    protocols: [
      'https'
    ]
    subscriptionRequired: false
  }
}
