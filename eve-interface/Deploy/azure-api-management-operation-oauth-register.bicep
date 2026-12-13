// The operation Register and its policy, in one file since a policy cannot exist without its operation.
param serviceName string
param namePrefix string
param oauthRegisterPolicy string

var oauthApiName = '${namePrefix}-oauth'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}/${namePrefix}-oauth-register'
  properties: {
    displayName: 'Register'
    method: 'POST'
    urlTemplate: '/register'
    responses: []
  }
}

resource operationPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}/${namePrefix}-oauth-register/policy'
  properties: {
    format: 'rawxml'
    value: oauthRegisterPolicy
  }
  dependsOn: [
    operation
  ]
}
