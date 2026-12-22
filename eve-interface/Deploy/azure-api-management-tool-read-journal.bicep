// The MCP tool read_journal: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var journalSchemaName = 'journalRequest'
var mcpServerName = '${namePrefix}-mcp'
var readJournalName = 'read_journal'
var restApiName = '${namePrefix}-functions'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${readJournalName}'
  properties: {
    displayName: 'read_journal'
    description: 'eve\'s journal, newest first.'
    method: 'POST'
    urlTemplate: '/read_journal/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: journalSchemaName
          typeName: 'ReadJournalRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output is the entries.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${readJournalName}'
  properties: {
    displayName: 'read_journal'
    description: 'eve\'s journal, her own thoughts, observations and intentions in her own words, newest first, by topic or words. Only an admin may call it. Call it when eve wants to recall what she has thought, or the person asks what is in her journal.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, readJournalName)
  }
  dependsOn: [
    operation
  ]
}
