// The MCP tool read_memory_file: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var hearthSchemaName = 'hearthRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var readMemoryFileName = 'read_memory_file'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${readMemoryFileName}'
  properties: {
    displayName: 'read_memory_file'
    description: 'One part of one memory file as Hearth holds it.'
    method: 'POST'
    urlTemplate: '/read_memory_file/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: hearthSchemaName
          typeName: 'ReadMemoryFileRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says whether Hearth answered, and its answer.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${readMemoryFileName}'
  properties: {
    displayName: 'read_memory_file'
    description: 'Reads one memory graph file from Hearth, the copy that counts, a part at a time, or an earlier version of it. Only an admin may call it. Call it when an answer needs what a memory file holds, or before changing one.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, readMemoryFileName)
  }
  dependsOn: [
    operation
  ]
}
