// A request schema on Eve Functions, ownerPress, which the operations of what waits for a press read their body by.
param serviceName string
param namePrefix string

var ownerPressSchemaName = 'ownerPressRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${ownerPressSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          GetWaitingAsksRequest: {
            type: 'object'
            properties: {}
          }
          AnswerWaitingAskRequest: {
            type: 'object'
            required: [
              'id'
              'yes'
            ]
            properties: {
              id: {
                type: 'string'
                description: 'The waiting ask, by the id get_waiting_asks gave.'
              }
              yes: {
                type: 'boolean'
                description: 'True starts it exactly as it was asked, false drops it.'
              }
            }
          }
        }
      }
    }
  }
}
