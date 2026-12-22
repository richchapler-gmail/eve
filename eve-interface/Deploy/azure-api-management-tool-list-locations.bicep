// The MCP tool list_locations: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var listLocationsName = 'list_locations'
var mcpServerName = '${namePrefix}-mcp'
var metadataSchemaName = 'metadataRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${listLocationsName}'
  properties: {
    displayName: 'list_locations'
    description: 'Every location GeoNames holds, nested.'
    method: 'POST'
    urlTemplate: '/list_locations/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: metadataSchemaName
          typeName: 'ListLocationsRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the locations and the names of each level.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${listLocationsName}'
  properties: {
    displayName: 'list_locations'
    description: 'Every location GeoNames holds for Eve, continents holding countries holding regions, by name, and how many names it holds of each level. Only an admin may call it. Call it when the person asks which locations Eve knows.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, listLocationsName)
  }
  dependsOn: [
    operation
  ]
}
