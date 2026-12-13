// One API's policy, passed in whole from C#, so the XML is written once beside the code that composes it.
param serviceName string
param namePrefix string
param mcpServerPolicy string

var mcpServerName = '${namePrefix}-mcp'

resource policy 'Microsoft.ApiManagement/service/apis/policies@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/policy'
  properties: {
    format: 'rawxml'
    value: mcpServerPolicy
  }
}
