// A request schema on Eve Functions, journal, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var journalSchemaName = 'journalRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${journalSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          ReadJournalRequest: {
            type: 'object'
            properties: {
              topic: {
                type: 'string'
                description: 'Only entries with this topic.'
              }
              words: {
                type: 'string'
                description: 'Only entries whose words include these.'
              }
              count: {
                type: 'integer'
                minimum: 1
                maximum: 200
                description: 'How many, newest first; 50 when left out.'
              }
            }
          }
          WriteJournalEntryRequest: {
            type: 'object'
            required: [
              'text'
            ]
            properties: {
              text: {
                type: 'string'
                description: 'The entry, in eve\'s own words.'
              }
              kind: {
                type: 'string'
                enum: [
                  'Thought'
                  'Observation'
                  'Intention'
                ]
                description: 'Thought when left out.'
              }
              topics: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'A few words the entry is about, so it can be found again.'
              }
              itemIds: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The queue items it gave rise to or concerns.'
              }
              corrects: {
                type: 'string'
                description: 'The entry this one corrects, which stays as it was.'
              }
            }
          }
        }
      }
    }
  }
}
