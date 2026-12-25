// The MCP tool write_memory_file: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var hearthSchemaName = 'hearthRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var writeMemoryFileName = 'write_memory_file'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${writeMemoryFileName}'
  properties: {
    displayName: 'write_memory_file'
    description: 'One part of a memory file, for Hearth to keep.'
    method: 'POST'
    urlTemplate: '/write_memory_file/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: hearthSchemaName
          typeName: 'WriteMemoryFileRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${writeMemoryFileName}'
  properties: {
    displayName: 'write_memory_file'
    description: 'Writes one memory graph file on Hearth, the copy that counts, whole or in parts; Hearth puts it in place only when every part is there and matches the sha256 given, and keeps the version before it. Only an admin may call it. Call it when the owner\'s memory files are to change; copies kept elsewhere follow it.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, writeMemoryFileName)
  }
  dependsOn: [
    operation
  ]
}
