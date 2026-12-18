// The API Eve Functions in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string
param functionAppHost string

@description('functions for the instance that owns the gateway; a sharing instance takes a path of its own, since two APIs cannot share one')
param apiPath string = 'functions'

var restApiName = '${namePrefix}-functions'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${restApiName}'
  properties: {
    displayName: 'Eve Functions'
    description: 'The function app\'s functions, each routed functions/<name>/invoke.'
    path: apiPath
    protocols: [
      'https'
    ]
    serviceUrl: 'https://${functionAppHost}/api/functions'
    subscriptionRequired: false
  }
}
