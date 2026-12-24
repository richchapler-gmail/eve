// A request schema on Eve Functions, hearth, which Eve Remote's operations read their body by.
param serviceName string
param namePrefix string

var hearthSchemaName = 'hearthRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${hearthSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          GetHearthStatusRequest: {
            type: 'object'
            properties: {}
          }
          StopHearthRequest: {
            type: 'object'
            properties: {}
          }
          StartHearthRequest: {
            type: 'object'
            properties: {}
          }
        }
      }
    }
  }
}
