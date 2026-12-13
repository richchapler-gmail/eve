// One API's policy, passed in whole from C#, so the XML is written once beside the code that composes it.
param serviceName string
param namePrefix string
param restApiPolicy string

var restApiName = '${namePrefix}-functions'

resource policy 'Microsoft.ApiManagement/service/apis/policies@2024-05-01' = {
  name: '${serviceName}/${restApiName}/policy'
  properties: {
    format: 'rawxml'
    value: restApiPolicy
  }
}
