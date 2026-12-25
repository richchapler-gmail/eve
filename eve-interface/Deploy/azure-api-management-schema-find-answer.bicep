// A request schema on Eve Functions, find-answer, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var findAnswerSchemaName = 'findAnswerRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${findAnswerSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          FindAnswerRequest: {
            type: 'object'
            required: [
              'question'
            ]
            properties: {
              question: {
                type: 'string'
                description: 'The question exactly as it would be asked, naming the thing it is about.'
              }
              timeZone: {
                type: 'string'
                description: 'The person\'s IANA time zone, such as America/Chicago, so each time reads in it; UTC when left out.'
              }
            }
          }
        }
      }
    }
  }
}
