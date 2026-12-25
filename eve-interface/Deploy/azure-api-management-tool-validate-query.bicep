// The MCP tool validate_query: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var validateQueryName = 'validate_query'
var mcpServerName = '${namePrefix}-mcp'
var validateQuerySchemaName = 'validateQueryRequest'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${validateQueryName}'
  properties: {
    displayName: 'validate_query'
    description: 'Whether a Data Explorer query keeps the rules for a fast one.'
    method: 'POST'
    urlTemplate: '/validate_query/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: validateQuerySchemaName
          typeName: 'ValidateQueryRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is whether it passed, each rule it meets badly with its line and what to write instead, and what was not judged.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${validateQueryName}'
  properties: {
    displayName: 'validate_query'
    description: 'Reads one Data Explorer query and says whether it passes: each rule for a fast query it breaks or may break, on which line and what to write instead, and whether Data Explorer can read it, from the plan it makes. The query is not run, but for what stands in a toscalar, stopped after 5 seconds; nothing is changed. Only an admin may call it. Call it before a query is added or changed, or when the person asks whether a query is a good one.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, validateQueryName)
  }
  dependsOn: [
    operation
  ]
}
