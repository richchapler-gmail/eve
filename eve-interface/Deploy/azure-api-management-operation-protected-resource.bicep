// The operation Eve MCP protected resource metadata and its policy, in one file since a policy cannot exist without its operation.
param serviceName string
param namePrefix string
param protectedResourcePolicy string

var mcpServerName = '${namePrefix}-mcp'
var protectedResourceApiName = '${namePrefix}-oauth-protected-resource'
var protectedResourceOperationName = '${namePrefix}-mcp-protected-resource'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${protectedResourceApiName}/${protectedResourceOperationName}'
  properties: {
    displayName: 'Eve MCP protected resource metadata'
    description: 'The sign-in Eve MCP asks for.'
    method: 'GET'
    urlTemplate: '/${mcpServerName}/mcp'
    responses: [
      {
        statusCode: 200
        description: 'The protected resource metadata as JSON.'
      }
    ]
  }
}

resource operationPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2024-05-01' = {
  name: '${serviceName}/${protectedResourceApiName}/${protectedResourceOperationName}/policy'
  properties: {
    format: 'rawxml'
    value: protectedResourcePolicy
  }
  dependsOn: [
    operation
  ]
}
