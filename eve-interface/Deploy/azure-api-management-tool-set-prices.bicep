// The MCP tool set_prices: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var pricesSchemaName = 'pricesRequest'
var restApiName = '${namePrefix}-functions'
var setPricesName = 'set_prices'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${setPricesName}'
  properties: {
    displayName: 'set_prices'
    description: 'A new price for one model, in force from now.'
    method: 'POST'
    urlTemplate: '/set_prices/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: pricesSchemaName
          typeName: 'SetPricesRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says whether the price was saved and why not.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${setPricesName}'
  properties: {
    displayName: 'set_prices'
    description: 'Sets a new price for one model Rates already prices, in force from now, appended so every earlier call keeps the price it ran at; a rate left out keeps the price in force. Only an admin may call it. Call it only when the person asks to change a model\'s price.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, setPricesName)
  }
  dependsOn: [
    operation
  ]
}
