// A request schema on Eve Functions, data size, which the operation that names it reads its body by.
param serviceName string
param namePrefix string

var dataSizeSchemaName = 'dataSizeRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${dataSizeSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          GetDataSizeRequest: {
            type: 'object'
            properties: {}
          }
        }
      }
    }
  }
}
