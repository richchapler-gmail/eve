// The MCP tool triage_errors: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var queueSchemaName = 'queueRequest'
var restApiName = '${namePrefix}-functions'
var triageErrorsName = 'triage_errors'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${triageErrorsName}'
  properties: {
    displayName: 'triage_errors'
    description: 'Logs\' errors of the last two hours, each cause put on one queue item at the top of Priority.'
    method: 'POST'
    urlTemplate: '/triage_errors/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: queueSchemaName
          typeName: 'TriageErrorsRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says how many errors were read and which causes were put on the queue.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${triageErrorsName}'
  properties: {
    displayName: 'triage_errors'
    description: 'Reads Logs\' ERROR rows of the last two hours, groups them by cause and puts each cause on one queue item of subject errors at the top of Priority: a new item, an open one counted again, or a done one reopened. A row already counted is not counted twice. Returns how many rows were read and each item changed. The errors pipeline runs it every quarter hour. Only an admin may call it. Call it when the person asks to triage errors now or to test triage_errors.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, triageErrorsName)
  }
  dependsOn: [
    operation
  ]
}
