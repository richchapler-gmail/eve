// One file of the web interface, the page or a script or style it names: its operation and its policy, together since a policy cannot exist without its operation.
param serviceName string
param namePrefix string
@description('the file, such as page or style, which ends its operation\'s name')
param fileName string
@description('its address under the web interface\'s own, empty for the page')
param address string
param policy string

var webInterfaceApiName = '${namePrefix}-web-interface'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${webInterfaceApiName}/${namePrefix}-web-interface-${fileName}'
  properties: {
    displayName: fileName == 'page' ? 'Page' : address
    method: 'GET'
    urlTemplate: '/${address}'
    responses: []
  }
}

resource operationPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2024-05-01' = {
  parent: operation
  name: 'policy'
  properties: {
    format: 'rawxml'
    value: policy
  }
}
