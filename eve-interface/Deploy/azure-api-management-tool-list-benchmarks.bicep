// The MCP tool list_benchmarks: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var benchmarksSchemaName = 'benchmarksRequest'
var listBenchmarksName = 'list_benchmarks'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${listBenchmarksName}'
  properties: {
    displayName: 'list_benchmarks'
    description: 'Each benchmark set and how much of it is loaded and staged.'
    method: 'POST'
    urlTemplate: '/list_benchmarks/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: benchmarksSchemaName
          typeName: 'ListBenchmarksRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the answer as JSON.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${listBenchmarksName}'
  properties: {
    displayName: 'list_benchmarks'
    description: 'Each benchmark set Eve is evaluated on: what it is, how many questions its publication holds, how many are loaded and from which revision, and how many are staged ready for an evaluation. Only an admin may call it. Call it when the person asks which benchmarks are loaded or staged.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, listBenchmarksName)
  }
  dependsOn: [
    operation
  ]
}
