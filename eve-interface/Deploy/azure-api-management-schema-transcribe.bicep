// A request schema on Eve Functions, transcribe, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var restApiName = '${namePrefix}-functions'
var transcribeSchemaName = 'transcribeTurnRequest'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${transcribeSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          TranscribeTurnRequest: {
            type: 'object'
            required: [
              'prompt'
              'response'
              'confidence'
            ]
            properties: {
              prompt: {
                type: 'string'
                description: 'Only the words the user typed, exactly as they typed them. Never put pasted text, an attachment, or a description of an image here; a message that is only a picture is an empty prompt.'
              }
              pasted: {
                type: 'string'
                description: 'Text the user pasted or attached with the message, exactly as given, apart from what they typed. Leave it out when there was none.'
              }
              response: {
                type: 'string'
                description: 'Your whole answer to that message, exactly as you gave it.'
              }
              confidence: {
                type: 'integer'
                minimum: 0
                maximum: 100
                description: 'How sure your answer is, from 0 to 100: 0 when you did not know or could not answer, 100 when you are certain.'
              }
            }
          }
        }
      }
    }
  }
}
