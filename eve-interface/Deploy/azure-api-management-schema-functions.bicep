// A request schema on Eve Functions, functions, which the operation that names it reads its body by.
param serviceName string
param namePrefix string

var functionsSchemaName = 'functionsRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${functionsSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          GetFunctionsRequest: {
            type: 'object'
            properties: {}
          }
          FindCodeRequest: {
            type: 'object'
            properties: {
              words: {
                type: 'string'
                description: 'What to look for, in plain words or a name as the code writes it; left out for the pieces most others call.'
              }
            }
          }
        }
      }
    }
  }
}
