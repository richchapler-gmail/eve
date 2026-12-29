// The job tool refine_chunks: its REST operation and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

var refineChunksName = 'refine_chunks'
var jobServerName = '${namePrefix}-jobs-mcp'
var jobApiName = '${namePrefix}-jobs'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${jobApiName}/${refineChunksName}'
  properties: {
    displayName: refineChunksName
    description: 'Rechunks Bronze to Silver, then distills Silver to Gold.'
    method: 'POST'
    urlTemplate: '/refine_chunks/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: 'jobRequest'
          typeName: 'JobRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is what each person\'s memory came to.'
      }
    ]
  }
}

// A tool's name is unique across one gateway, so each instance leads its job tools with its prefix. platform-api-management-refuses-two-mcp-tools-of-one-name
resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${jobServerName}/${namePrefix}_${refineChunksName}'
  properties: {
    displayName: refineChunksName
    description: 'Refines everybody\'s memory within a budget: Silver made of what was said since the last run, then, unless Gold is paused, the subjects with new Silver distilled to Gold. Run by eve\'s Data Factory each quarter hour.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, jobApiName, refineChunksName)
  }
  dependsOn: [
    operation
  ]
}
