// The operation Metadata and its policy, in one file since a policy cannot exist without its operation.
param serviceName string
param namePrefix string
param oauthMetadataPolicy string

var oauthApiName = '${namePrefix}-oauth'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}/${namePrefix}-oauth-local-metadata'
  properties: {
    displayName: 'Metadata'
    method: 'GET'
    urlTemplate: '/.well-known/oauth-authorization-server'
    responses: []
  }
}

resource operationPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2024-05-01' = {
  name: '${serviceName}/${oauthApiName}/${namePrefix}-oauth-local-metadata/policy'
  properties: {
    format: 'rawxml'
    value: oauthMetadataPolicy
  }
  dependsOn: [
    operation
  ]
}
