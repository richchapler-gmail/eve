// The MCP tool get_data_size: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getDataSizeName = 'get_data_size'
var mcpServerName = '${namePrefix}-mcp'
var dataSizeSchemaName = 'dataSizeRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getDataSizeName}'
  properties: {
    displayName: 'get_data_size'
    description: 'How much each table holds and how much was written to it.'
    method: 'POST'
    urlTemplate: '/get_data_size/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: dataSizeSchemaName
          typeName: 'GetDataSizeRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is each table with its size and writes, and the last fourteen days\' writes.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getDataSizeName}'
  properties: {
    displayName: 'get_data_size'
    description: 'How much eve stores: each Data Explorer table with its rows, its size in bytes, how much of it is in the hot cache and for how many days, how long it is kept, and the writes, rows and bytes the last day added, then every write of the last fourteen UTC days by day. Read from the cluster\'s own statistics, up to 15 minutes old. Only an admin may call it. Call it when the person asks how much eve stores, what is growing, or whether storage could cost less, or a page draws it.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getDataSizeName)
  }
  dependsOn: [
    operation
  ]
}
