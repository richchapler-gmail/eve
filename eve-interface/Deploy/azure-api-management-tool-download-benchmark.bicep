// The MCP tool download_benchmark: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var benchmarkSchemaName = 'benchmarkRequest'
var downloadBenchmarkName = 'download_benchmark'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${downloadBenchmarkName}'
  properties: {
    displayName: 'download_benchmark'
    description: 'Fetches a benchmark set\'s published files into eve\'s storage, each only when its source has changed since the copy kept; runs in Azure after it answers.'
    method: 'POST'
    urlTemplate: '/download_benchmark/invoke'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${downloadBenchmarkName}'
  properties: {
    displayName: 'download_benchmark'
    description: 'Downloads one benchmark set from its published source into eve\'s storage, fetching a file again only when its source has changed since the copy kept, ready for import_benchmark. Only an admin may call it; it starts the work and answers at once, and read_logs with type import shows how far it has got. Call it only when the person asks to download a benchmark.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, downloadBenchmarkName)
  }
  dependsOn: [
    operation
  ]
}
