// A request schema on Eve Functions, read-logs, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var readLogsSchemaName = 'readLogsRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${readLogsSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          ReadLogsRequest: {
            type: 'object'
            properties: {
              minutes: {
                type: 'integer'
                description: 'How far back to read, in minutes; 60 when left out, at most 10080.'
              }
              type: {
                type: 'string'
                description: 'One Type, such as deploy, update, test, enrich_prompt or windows; every Type when left out.'
              }
              level: {
                type: 'string'
                description: 'ERROR, WARN or INFO; every level when left out.'
              }
              search: {
                type: 'string'
                description: 'Text a row\'s message or detail must hold; every row when left out.'
              }
              limit: {
                type: 'integer'
                description: 'The most rows read, newest first; 100 when left out, at most 1000.'
              }
              detail: {
                type: 'boolean'
                description: 'True to show each row\'s detail beneath it.'
              }
            }
          }
        }
      }
    }
  }
}
