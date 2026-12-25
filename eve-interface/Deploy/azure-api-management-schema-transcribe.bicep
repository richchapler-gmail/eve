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
                description: 'Only the words the user typed, exactly as they typed them. Never put pasted text, an attachment, or a description of an image here; a message that is only a picture is an empty prompt. One message only: never join several things said out loud with a slash or anything else, since each goes in call.'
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
              call: {
                type: 'string'
                description: 'Only when the user talked by voice before this message and lines of that call reached you that were not sent yet: a JSON list of them, oldest first, one entry for each thing they said, such as [{"prompt": "what they said", "response": "what was answered out loud, empty when nothing was", "saidAt": "2026-12-24T09:14:05-06:00"}]. Their words exactly as they reached you, each time with its offset from UTC, the minute alone when that is all you know; never a line already sent, nor one already in prompt. Leave it out of a typed chat.'
              }
            }
          }
        }
      }
    }
  }
}
