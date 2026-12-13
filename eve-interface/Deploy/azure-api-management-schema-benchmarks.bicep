// A request schema on Eve Functions, benchmarks, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var benchmarksSchemaName = 'benchmarksRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${benchmarksSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          ListBenchmarksRequest: {
            type: 'object'
            properties: {}
          }
          GetQuestionsRequest: {
            type: 'object'
            required: [
              'flavor'
            ]
            properties: {
              flavor: {
                type: 'string'
                description: 'The set, by one of list_benchmarks\' ids.'
              }
              type: {
                type: 'string'
                description: 'Only questions of this type, or abstention.'
              }
              search: {
                type: 'string'
                description: 'Only questions whose words, answer or id hold this.'
              }
              page: {
                type: 'integer'
                minimum: 0
                description: 'Which page of 50, from 0.'
              }
              uncontested: {
                type: 'boolean'
                description: 'Whether questions in play are shown; true when left out.'
              }
              contested: {
                type: 'boolean'
                description: 'Whether contested questions are shown; true when left out.'
              }
            }
          }
          GetQuestionSetsRequest: {
            type: 'object'
            required: [
              'flavor'
            ]
            properties: {
              flavor: {
                type: 'string'
                description: 'The set, by one of list_benchmarks\' ids.'
              }
              version: {
                type: 'string'
                description: 'The question set version; the newest when left out.'
              }
            }
          }
        }
      }
    }
  }
}
