// A request schema on Eve Functions, enrich, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var enrichSchemaName = 'enrichPromptRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${enrichSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          EnrichPromptRequest: {
            type: 'object'
            required: [
              'prompt'
            ]
            properties: {
              prompt: {
                type: 'string'
                description: 'Only the words the user typed, exactly as they typed them.'
              }
              timeZone: {
                type: 'string'
                description: 'The user\'s IANA time zone, such as America/Chicago, so remembered times read in it. Leave it out when not known.'
              }
            }
          }
        }
      }
    }
  }
}
