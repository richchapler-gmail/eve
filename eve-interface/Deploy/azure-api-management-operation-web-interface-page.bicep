// The operation Page and its policy, in one file since a policy cannot exist without its operation.
param serviceName string
param namePrefix string
param webInterfacePagePolicy string

var webInterfaceApiName = '${namePrefix}-web-interface'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${webInterfaceApiName}/${namePrefix}-web-interface-page'
  properties: {
    displayName: 'Page'
    method: 'GET'
    urlTemplate: '/'
    responses: []
  }
}

resource operationPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2024-05-01' = {
  name: '${serviceName}/${webInterfaceApiName}/${namePrefix}-web-interface-page/policy'
  properties: {
    format: 'rawxml'
    value: webInterfacePagePolicy
  }
  dependsOn: [
    operation
  ]
}
