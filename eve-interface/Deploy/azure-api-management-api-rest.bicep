// The API Eve Functions in the gateway; its policy and operations are files of their own.
param serviceName string
param namePrefix string
@description('the name shown for this API; an instance sharing another\'s gateway puts its prefix first, since API Management refuses two APIs of one display name')
param displayName string = 'Eve Functions'
param functionAppHost string

@description('functions for the instance that owns the gateway; a sharing instance takes a path of its own, since two APIs cannot share one')
param apiPath string = 'functions'

var restApiName = '${namePrefix}-functions'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${restApiName}'
  properties: {
    displayName: displayName
    description: 'The function app\'s functions, each routed functions/<name>/invoke.'
    path: apiPath
    protocols: [
      'https'
    ]
    serviceUrl: 'https://${functionAppHost}/api/functions'
    subscriptionRequired: false
  }
}
