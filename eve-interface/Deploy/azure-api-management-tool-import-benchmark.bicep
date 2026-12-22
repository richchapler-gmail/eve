// The MCP tool import_benchmark: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var benchmarkSchemaName = 'benchmarkRequest'
var importBenchmarkName = 'import_benchmark'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${importBenchmarkName}'
  properties: {
    displayName: 'import_benchmark'
    description: 'Loads a downloaded benchmark set\'s questions and sessions into Questions and Conversations; runs in Azure after it answers.'
    method: 'POST'
    urlTemplate: '/import_benchmark/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: benchmarkSchemaName
          typeName: 'BenchmarkRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is one text saying the step has started and where to watch it.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${importBenchmarkName}'
  properties: {
    displayName: 'import_benchmark'
    description: 'Loads a downloaded benchmark set\'s questions and sessions into Data Explorer, rewriting a set that is not LongMemEval\'s own first, ready for stage_benchmark; a set already loaded from the same files is left as it is. Only an admin may call it; it starts the work and answers at once, and read_logs with type import shows how far it has got. Call it only when the person asks to import a benchmark.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, importBenchmarkName)
  }
  dependsOn: [
    operation
  ]
}
