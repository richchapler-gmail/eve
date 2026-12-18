// The operation Eve Sign-In Metadata and its policy, in one file since a policy cannot exist without its operation.
param serviceName string
param namePrefix string
param oauthMetadataPolicy string

@description('Under the owning instance\'s path, the issuer\'s own; under a sharing instance\'s, which already names it, nothing more')
param urlTemplate string = '/${namePrefix}-oauth'

var oauthMetadataApiName = '${namePrefix}-oauth-authorization-server'
var oauthMetadataOperationName = '${namePrefix}-oauth-metadata'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${oauthMetadataApiName}/${oauthMetadataOperationName}'
  properties: {
    displayName: 'Eve Sign-In Metadata'
    method: 'GET'
    urlTemplate: urlTemplate
    responses: []
  }
}

resource operationPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2024-05-01' = {
  parent: operation
  name: 'policy'
  properties: {
    format: 'rawxml'
    value: oauthMetadataPolicy
  }
}
