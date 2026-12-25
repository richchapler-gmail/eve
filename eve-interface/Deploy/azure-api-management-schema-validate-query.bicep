// A request schema on Eve Functions, validate query, which the operation that names it reads its body by.
param serviceName string
param namePrefix string

var validateQuerySchemaName = 'validateQueryRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${validateQuerySchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          ValidateQueryRequest: {
            type: 'object'
            required: [
              'query'
            ]
            properties: {
              query: {
                type: 'string'
                description: 'The query to judge, whole, as it would be sent, with every value it is given in place.'
              }
            }
          }
        }
      }
    }
  }
}
