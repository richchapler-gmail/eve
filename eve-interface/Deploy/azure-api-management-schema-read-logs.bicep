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
          SendLogRequest: {
            type: 'object'
            required: [
              'run'
              'message'
            ]
            properties: {
              run: {
                type: 'string'
                description: 'What is running, by name, the same on every line, such as Scheduled Eve.'
              }
              message: {
                type: 'string'
                description: 'What is happening, in one plain sentence: what it started, chose, did or finished, or what failed in the failure\'s own words. Nothing personal and no secret.'
              }
              level: {
                type: 'string'
                enum: [
                  'INFO'
                  'WARN'
                  'ERROR'
                ]
                description: 'INFO when left out; WARN for something that failed and is being mended; ERROR for what stopped the run, which is put on the queue as an error.'
              }
              itemId: {
                type: 'string'
                description: 'The queue item the run is working on, such as q-0a1b2c3d4e.'
              }
            }
          }
        }
      }
    }
  }
}
