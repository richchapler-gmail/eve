// A request schema on Eve Functions, cost, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var costSchemaName = 'costRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${costSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          CostRequest: {
            type: 'object'
            properties: {
              days: {
                type: 'integer'
                minimum: 1
                maximum: 30
                description: 'How many UTC days through today to give a row each; 7 when left out.'
              }
              range: {
                type: 'string'
                enum: [
                  'MonthToDate'
                  'Last30Days'
                  'Last7Days'
                  'Last2Days'
                ]
                description: 'The span each vendor\'s total and the cost per turn cover; MonthToDate when left out.'
              }
              callsSince: {
                type: 'string'
                description: 'A UTC day written yyyy-MM-dd; every day from it on lists its calls and meters beneath it, about 100 KB a day. None are listed when left out.'
              }
            }
          }
        }
      }
    }
  }
}
