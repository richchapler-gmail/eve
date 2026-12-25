// The MCP tool list_memory_files: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var hearthSchemaName = 'hearthRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var listMemoryFilesName = 'list_memory_files'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${listMemoryFilesName}'
  properties: {
    displayName: 'list_memory_files'
    description: 'The memory files Hearth holds, asked through Eve Remote.'
    method: 'POST'
    urlTemplate: '/list_memory_files/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: hearthSchemaName
          typeName: 'ListMemoryFilesRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${listMemoryFilesName}'
  properties: {
    displayName: 'list_memory_files'
    description: 'Lists the memory graph files as Hearth, the owner\'s home computer, holds them, the copy that counts: each with its size, sha256, when it was saved and its earlier versions. Only an admin may call it. Call it to see whether a copy kept elsewhere is current, or before reading or writing one.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, listMemoryFilesName)
  }
  dependsOn: [
    operation
  ]
}
