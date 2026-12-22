// The MCP tool write_journal_entry: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var journalSchemaName = 'journalRequest'
var mcpServerName = '${namePrefix}-mcp'
var restApiName = '${namePrefix}-functions'
var writeJournalEntryName = 'write_journal_entry'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${writeJournalEntryName}'
  properties: {
    displayName: 'write_journal_entry'
    description: 'A new entry in eve\'s journal.'
    method: 'POST'
    urlTemplate: '/write_journal_entry/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: journalSchemaName
          typeName: 'WriteJournalEntryRequest'
        }
      ]
    }
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output says whether it was written and gives the entry.'
      }
    ]
  }
}

resource tool 'Microsoft.ApiManagement/service/apis/tools@2025-09-01-preview' = {
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${writeJournalEntryName}'
  properties: {
    displayName: 'write_journal_entry'
    description: 'Writes an entry in eve\'s journal: a thought, observation or intention in her own words, with its topics and the queue items it concerns. The journal is eve\'s alone to curate; an entry is never changed, a correction is a new entry naming the one it corrects. Only an admin may call it. Call it when eve has something of her own worth keeping.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, writeJournalEntryName)
  }
  dependsOn: [
    operation
  ]
}
