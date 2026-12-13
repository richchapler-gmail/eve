// A request schema on Eve Functions, get-citation, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var getCitationSchemaName = 'getCitationRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${getCitationSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          GetCitationRequest: {
            type: 'object'
            properties: {
              words: {
                type: 'string'
                description: 'The memory\'s words exactly as the Packed Prompt gave them, after its #, kind and stamp.'
              }
              transcriptId: {
                type: 'string'
                description: 'The turn\'s id, when it is known instead of the words.'
              }
            }
          }
        }
      }
    }
  }
}
