// The MCP tool try_recall: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var tryRecallName = 'try_recall'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${tryRecallName}'
  properties: {
    displayName: 'try_recall'
    description: 'What comes back for a prompt through nodes, beside what comes back today.'
    method: 'POST'
    urlTemplate: '/try_recall/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'TryRecallRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${tryRecallName}'
  properties: {
    displayName: 'try_recall'
    description: 'Shows what would come back for some words if memories were found through nodes, as the Recall Rule Set draws it, beside what comes back today. Its nouns and places are matched to the nearest Gold, Silver and Bronze nodes by cosine similarity, the memories tied to those nodes are read, and they alone are scored against the words. Returns each word with its nearest nodes and their scores, how many nodes stand at each score, and for both ways the memories packed, the ones that just missed with why, how many were scored and the time it took; with turn true, the words packed as they would be if sent, as a turn; with timed true, how long each part of the search took; with things true, the things the words name instead, found six ways side by side, and with both things and turn, the turn packed by what the Tin Node prompt names. Nothing is written and nothing eve does changes. Only an admin may call it. Call it when the person asks what recall through nodes would bring back, or how well the things in some words are found.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, tryRecallName)
  }
  dependsOn: [
    operation
  ]
}
