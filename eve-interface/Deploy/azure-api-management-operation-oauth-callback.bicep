// The operation Callback and its policy, in one file since a policy cannot exist without its operation.
param serviceName string
param namePrefix string
param oauthCallbackPolicy string

var oauthApiName = '${namePrefix}-oauth'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}/${namePrefix}-oauth-callback'
  properties: {
    displayName: 'Callback'
    method: 'GET'
    urlTemplate: '/callback'
    responses: []
  }
}

resource operationPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}/${namePrefix}-oauth-callback/policy'
  properties: {
    format: 'rawxml'
    value: oauthCallbackPolicy
  }
  dependsOn: [
    operation
  ]
}
