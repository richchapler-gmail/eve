// The MCP tool get_cost: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var costSchemaName = 'costRequest'
var getCostName = 'get_cost'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getCostName}'
  properties: {
    displayName: 'get_cost'
    description: 'What eve has cost, each UTC day\'s Claude and Azure apart and together, and the month to date with its projection.'
    method: 'POST'
    urlTemplate: '/get_cost/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: costSchemaName
          typeName: 'CostRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the days, the month to date and the projected month with how each was reached, each vendor over the range with the last day it reported, cost per turn, who was paid this month, and the month by vendor, part and day, in USD, a figure the data cannot reach being null.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${getCostName}'
  properties: {
    displayName: 'get_cost'
    description: 'What eve has cost: a row per UTC day with Claude, Azure and the total, the month to date and the projected month, each vendor over a range with the last day it reported, cost per turn, who was paid this month, the month by vendor, part and day, and each day\'s Azure split between the live eve and the test copy, in USD, from the same figures as the desktop\'s Costs page; a figure the data cannot reach is null, not zero. Each day says how many calls or meters it holds; pass callsSince to list them. Only an admin may call it. Call it when the person asks what eve costs or a page draws its costs.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, getCostName)
  }
  dependsOn: [
    operation
  ]
}
