// The MCP tool purge_data: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var configureSchemaName = 'configureRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var purgeDataName = 'purge_data'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${purgeDataName}'
  properties: {
    displayName: 'purge_data'
    description: 'One kind of recorded data emptied for whom the body names.'
    method: 'POST'
    urlTemplate: '/purge_data/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: configureSchemaName
          typeName: 'PurgeDataRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${purgeDataName}'
  properties: {
    displayName: 'purge_data'
    description: 'Empties one kind of eve\'s recorded data, transcripts, graph, logs or costs, or deletes what the graph\'s capture rule now rejects or the turns scheduled runs once recorded, for one person, everyone but one, every trial user or everyone; it cannot be undone. From a chat it only asks: nothing is erased until the person presses Yes at the top of eve\'s web page, so tell them it waits there. Only an admin may call it. Call it only when the person explicitly asks to purge that data, naming the kind and whose.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, purgeDataName)
  }
  dependsOn: [
    operation
  ]
}
