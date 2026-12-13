// The operation Authorize and its policy, in one file since a policy cannot exist without its operation.
param serviceName string
param namePrefix string
param oauthAuthorizePolicy string

var oauthApiName = '${namePrefix}-oauth'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}/${namePrefix}-oauth-authorize'
  properties: {
    displayName: 'Authorize'
    method: 'GET'
    urlTemplate: '/authorize'
    responses: []
  }
}

resource operationPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}/${namePrefix}-oauth-authorize/policy'
  properties: {
    format: 'rawxml'
    value: oauthAuthorizePolicy
  }
  dependsOn: [
    operation
  ]
}
