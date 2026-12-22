// The MCP tool stage_benchmark: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var benchmarkSchemaName = 'benchmarkRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var stageBenchmarkName = 'stage_benchmark'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${stageBenchmarkName}'
  properties: {
    displayName: 'stage_benchmark'
    description: 'Writes an imported benchmark set\'s questions into StagedBenchmarkTurns; runs in Azure after it answers.'
    method: 'POST'
    urlTemplate: '/stage_benchmark/invoke'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${stageBenchmarkName}'
  properties: {
    displayName: 'stage_benchmark'
    description: 'Stages an imported benchmark set\'s questions so evaluations can play them. Only an admin may call it; it starts the work and answers at once, and read_logs with type import shows when its questions are ready. Call it only when the person asks to stage a benchmark.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, stageBenchmarkName)
  }
  dependsOn: [
    operation
  ]
}
