// The operation Token and its policy, in one file since a policy cannot exist without its operation.
param serviceName string
param namePrefix string
param oauthTokenPolicy string

var oauthApiName = '${namePrefix}-oauth'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}/${namePrefix}-oauth-token'
  properties: {
    displayName: 'Token'
    method: 'POST'
    urlTemplate: '/token'
    responses: []
  }
}

resource operationPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}/${namePrefix}-oauth-token/policy'
  properties: {
    format: 'rawxml'
    value: oauthTokenPolicy
  }
  dependsOn: [
    operation
  ]
}
