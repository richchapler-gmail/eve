// A request schema on Eve Functions, benchmark, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var benchmarkSchemaName = 'benchmarkRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${benchmarkSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          BenchmarkRequest: {
            type: 'object'
            required: [
              'set'
            ]
            properties: {
              set: {
                type: 'string'
                enum: [
                  'oracle'
                  's'
                  'm'
                  'locomo'
                  'mab-cr'
                  'mab-ar'
                  'mab-ttl'
                  'mab-lru'
                  'perltqa'
                  'beam-100k'
                  'beam-500k'
                  'beam-1m'
                ]
                description: 'The benchmark set, by id: oracle, s and m are LongMemEval\'s; locomo; mab-cr, mab-ar, mab-ttl and mab-lru are MemoryAgentBench\'s parts; perltqa; beam-100k, beam-500k and beam-1m are BEAM\'s scales.'
              }
            }
          }
        }
      }
    }
  }
}
