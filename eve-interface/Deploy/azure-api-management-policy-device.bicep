// The device API's policy, passed in whole from C#, so the XML is written once beside the code that composes it.
param serviceName string
param namePrefix string
param devicePolicy string

var deviceApiName = '${namePrefix}-device'

resource policy 'Microsoft.ApiManagement/service/apis/policies@2024-05-01' = {
  name: '${serviceName}/${deviceApiName}/policy'
  properties: {
    format: 'rawxml'
    value: devicePolicy
  }
}
