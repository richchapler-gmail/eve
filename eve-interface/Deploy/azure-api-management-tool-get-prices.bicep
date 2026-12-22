// The MCP tool get_prices: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var getPricesName = 'get_prices'
var mcpServerName = '${namePrefix}-mcp'
var pricesSchemaName = 'pricesRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getPricesName}'
  properties: {
    displayName: 'get_prices'
    description: 'Every model\'s price per million tokens, in force and over time.'
    method: 'POST'
    urlTemplate: '/get_prices/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: pricesSchemaName
          typeName: 'PricesRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is each model with its price in force and its history, in USD per million tokens.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getPricesName}'
  properties: {
    displayName: 'get_prices'
    description: 'What each model costs per million tokens, input, cache write, cache read and output, the price in force and every price it has had with the date it took effect, from the Rates table that prices every call. Only an admin may call it. Call it when the person asks what a model costs or how its price has changed, or a page draws prices.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getPricesName)
  }
  dependsOn: [
    operation
  ]
}
