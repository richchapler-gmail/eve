// The MCP tool suspect_jokes: its REST operation on Eve Functions and the tool that offers it, in one file since a tool cannot exist without its operation.
param serviceName string
param namePrefix string

@description('Leads each tool\'s name on a shared gateway, where a tool\'s name is unique across every MCP server')
param toolNamePrefix string = ''

var mcpServerName = '${namePrefix}-mcp'
var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'
var suspectJokesName = 'suspect_jokes'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${suspectJokesName}'
  properties: {
    displayName: 'suspect_jokes'
    description: 'The person\'s kept chunks that may only have been jokes, suspected by Haiku a page of turns at a time; nothing is changed.'
    method: 'POST'
    urlTemplate: '/suspect_jokes/invoke'
    request: {
      representations: [
        {
          contentType: 'application/json'
          schemaId: operationalSchemaName
          typeName: 'SuspectJokesRequest'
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
  name: '${serviceName}/${mcpServerName}/${toolNamePrefix}${suspectJokesName}'
  properties: {
    displayName: 'suspect_jokes'
    description: 'Reads up to 100 of the person asking\'s turns, newest first, and has Haiku name the kept chunks that were probably only a joke though filed as a statement, an opinion, a preference or a plan. It only suspects and changes nothing: whoever asked reads each one in its turn\'s words and files the real jokes with mark_jokes. Returns each suspect with its key, kind and why, under what was said; how many chunks were read and are left; and next, the moment to send as before for the next page. Only an admin may call it. Call it to look for jokes remembered as statements.'
    operationId: resourceId('Microsoft.ApiManagement/service/apis/operations', serviceName, restApiName, suspectJokesName)
  }
  dependsOn: [
    operation
  ]
}
