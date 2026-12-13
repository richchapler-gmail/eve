// The API MaaS Web Interface in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string

var webInterfaceApiName = '${namePrefix}-web-interface'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${webInterfaceApiName}'
  properties: {
    displayName: 'MaaS Web Interface'
    description: 'The web interface, version zero: one page the gateway serves itself, signing in through the gateway\'s own OAuth and reading eve through Eve MCP alone.'
    path: namePrefix
    protocols: [
      'https'
    ]
    subscriptionRequired: false
  }
}
