// The MCP tool set_memory_thumb: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var setMemoryThumbName = 'set_memory_thumb'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setMemoryThumbName}'
  properties: {
    displayName: 'set_memory_thumb'
    description: 'A thumb down on one memory of the person asking, or that thumb taken back.'
    method: 'POST'
    urlTemplate: '/set_memory_thumb/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'SetMemoryThumbRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setMemoryThumbName}'
  properties: {
    displayName: 'set_memory_thumb'
    description: 'Puts a thumb down on one memory of the person asking, by its words, so it is never used again: that memory and every one on the same line that says the same, the Bronze beneath it and the Silver and Gold made from it, are left out of recall, the graph and the making of Gold. Nothing is deleted, and none takes the thumb back with what went down with it. Returns each memory it took out. It holds for the person asking alone. Only an admin may call it. Call it only when the person says outright that a memory is wrong, nonsense or not to be used again, never on your own judgment.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setMemoryThumbName)
  }
  dependsOn: [
    operation
  ]
}
